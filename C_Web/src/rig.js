// MediaPipe の推定結果を VRM のボーン回転と表情に変換する
//
// 回転の計算は Kalidokit に任せる。Kalidokit の出力は
// 「VRM0 のボーン軸 + ミラー（演者の右手 → アバターの左手）」前提なので、
//   - VRM0 モデル: そのまま適用
//   - VRM1 モデル: クォータニオンの x, z を反転して適用
import * as THREE from 'three';
import * as Kalidokit from 'kalidokit/dist/kalidokit.es.js';
import { CONFIG } from './config.js';

const FINGERS = ['Thumb', 'Index', 'Middle', 'Ring', 'Little'];
const JOINTS = ['Proximal', 'Intermediate', 'Distal'];

// Kalidokit のボーン名 → three-vrm(VRM1 形式) のボーン名
function toVrmBoneName(name) {
  let n = name;
  // VRM0 の Thumb Proximal/Intermediate/Distal は VRM1 では Metacarpal/Proximal/Distal
  n = n.replace('ThumbProximal', 'ThumbMetacarpal').replace('ThumbIntermediate', 'ThumbProximal');
  return n.charAt(0).toLowerCase() + n.slice(1);
}

const clamp01 = (v) => Math.min(1, Math.max(0, v));
const remap = (v, min, max) => clamp01(((v ?? 0) - min) / (max - min));
const smoothK = (k, delta) => 1 - Math.pow(1 - k, delta * 60); // フレームレート非依存の lerp 係数

const _euler = new THREE.Euler();

// 体のヨー（左右の向き）が大きすぎる推定は誤検出とみなして 0 に、それ以外は ±0.7rad に収める
function facingOnly(rot) {
  const y = rot?.y ?? 0;
  const yy = Math.abs(y) > 1.2 ? 0 : THREE.MathUtils.clamp(y, -0.7, 0.7);
  return { x: rot?.x ?? 0, y: yy, z: THREE.MathUtils.clamp(rot?.z ?? 0, -0.5, 0.5) };
}

export class AvatarRig {
  constructor(vrm) {
    this.vrm = vrm;
    this.isVRM0 = vrm.meta?.metaVersion === '0';
    this.targets = new Map(); // vrmBoneName -> Quaternion
    this.expr = { blinkLeft: 0, blinkRight: 0, aa: 0, ih: 0, ou: 0, ee: 0, oh: 0, happy: 0 };
    this.exprTarget = { ...this.expr };
    this.gaze = { yaw: 0, pitch: 0 };
    this.gazeTarget = { yaw: 0, pitch: 0 };
    this.enableHappy = true;
    this.lastHandSeen = { Left: 0, Right: 0 };
    this.restArms();
  }

  // Kalidokit の Euler(ラジアン) を目標回転としてセット
  setBone(kalidoName, rot, damp = 1) {
    if (!rot) return;
    const name = toVrmBoneName(kalidoName);
    const node = this.vrm.humanoid.getNormalizedBoneNode(name);
    if (!node) return;
    _euler.set((rot.x ?? 0) * damp, (rot.y ?? 0) * damp, (rot.z ?? 0) * damp, rot.rotationOrder || 'XYZ');
    const q = new THREE.Quaternion().setFromEuler(_euler);
    if (!this.isVRM0) {
      q.x *= -1;
      q.z *= -1;
    }
    this.targets.set(name, q);
  }

  // 腕を下ろした待機ポーズ（VRM0 軸での値）
  restArms() {
    this.setBone('RightUpperArm', { x: 0, y: 0, z: -1.25 });
    this.setBone('LeftUpperArm', { x: 0, y: 0, z: 1.25 });
    this.setBone('RightLowerArm', { x: 0, y: 0, z: 0 });
    this.setBone('LeftLowerArm', { x: 0, y: 0, z: 0 });
    this.relaxHand('Left');
    this.relaxHand('Right');
  }

  relaxHand(side) {
    this.setBone(`${side}Hand`, { x: 0, y: 0, z: 0 });
    for (const f of FINGERS) for (const j of JOINTS) this.setBone(`${side}${f}${j}`, { x: 0, y: 0, z: 0 });
  }

  // 推定結果を受け取って目標値を更新
  applyTracking(res, opts) {
    const { imageSize } = res;
    let riggedPose = null;

    // ---- 顔 ----
    const faceLm = res.face?.faceLandmarks?.[0];
    if (faceLm) {
      const rf = Kalidokit.Face.solve(faceLm, { runtime: 'mediapipe', imageSize, smoothBlink: false });
      if (rf) {
        this.setBone('Neck', rf.head, 0.7);
        if (!opts.enableBody) this.setBone('Spine', rf.head, 0.2);
        // 視線（Kalidokit の pupil は -1〜1 程度）
        this.gazeTarget.yaw = THREE.MathUtils.clamp(rf.pupil.x, -1, 1) * 25;
        this.gazeTarget.pitch = THREE.MathUtils.clamp(rf.pupil.y, -1, 1) * 15;
      }
    }
    const cats = res.face?.faceBlendshapes?.[0]?.categories;
    if (cats) this.applyBlendshapes(cats);

    // ---- 体 ----
    const poseWorld = res.pose?.worldLandmarks?.[0];
    const pose2d = res.pose?.landmarks?.[0];
    if (opts.enableBody && poseWorld && pose2d) {
      riggedPose = Kalidokit.Pose.solve(poseWorld, pose2d, { runtime: 'mediapipe', imageSize, enableLegs: false });
      if (riggedPose) {
        this.lastPose = riggedPose;
        // 体の向きは推定が飛びやすいので、正面付近だけを使う（後ろ向きは無視）
        const hip = facingOnly(riggedPose.Hips.rotation);
        const spine = facingOnly(riggedPose.Spine);
        this.setBone('Hips', { x: 0, y: hip.y, z: hip.z }, 0.5);
        this.setBone('Chest', spine, 0.25);
        this.setBone('Spine', spine, 0.45);
        this.setBone('RightUpperArm', riggedPose.RightUpperArm);
        this.setBone('RightLowerArm', riggedPose.RightLowerArm);
        this.setBone('LeftUpperArm', riggedPose.LeftUpperArm);
        this.setBone('LeftLowerArm', riggedPose.LeftLowerArm);
        this._poseHand = { Left: riggedPose.LeftHand, Right: riggedPose.RightHand };
      }
    } else if (!opts.enableBody) {
      this.restArms();
      this.setBone('Hips', { x: 0, y: 0, z: 0 });
      this.setBone('Chest', { x: 0, y: 0, z: 0 });
    }

    // ---- 手 ----
    if (opts.enableHands && res.hands) {
      const hands = res.hands.landmarks || [];
      const handed = res.hands.handednesses || res.hands.handedness || [];
      hands.forEach((lm, i) => {
        const side = this.avatarSideForHand(lm, pose2d, handed[i]);
        if (!side) return;
        const rh = Kalidokit.Hand.solve(lm, side);
        if (!rh) return;
        this.lastHandSeen[side] = res.time;
        const poseHand = this._poseHand?.[side];
        this.setBone(`${side}Hand`, {
          x: rh[`${side}Wrist`].x,
          y: rh[`${side}Wrist`].y,
          z: poseHand ? poseHand.z : rh[`${side}Wrist`].z,
        });
        for (const f of FINGERS) for (const j of JOINTS) this.setBone(`${side}${f}${j}`, rh[`${side}${f}${j}`]);
      });
    }
    // しばらく見えない手は脱力
    for (const side of ['Left', 'Right']) {
      if (res.time - this.lastHandSeen[side] > 500) this.relaxHand(side);
    }
  }

  // 検出された手が「アバターのどちらの手」になるかを決める（ミラー表示前提）
  // 演者の右手 → アバターの左手
  avatarSideForHand(handLm, pose2d, handedness) {
    const wrist = handLm[0];
    if (pose2d) {
      // Pose の手首（15: 演者の左, 16: 演者の右）に近いほうを採用
      const d15 = Math.hypot(wrist.x - pose2d[15].x, wrist.y - pose2d[15].y);
      const d16 = Math.hypot(wrist.x - pose2d[16].x, wrist.y - pose2d[16].y);
      return d16 < d15 ? 'Left' : 'Right';
    }
    // Pose が無いときは HandLandmarker のラベルを使う
    // （ラベルは鏡像前提なので、非反転映像では "Left" = 演者の右手 = アバターの左手）
    const label = handedness?.[0]?.categoryName;
    return label === 'Left' ? 'Left' : label === 'Right' ? 'Right' : null;
  }

  applyBlendshapes(cats) {
    const bs = {};
    for (const c of cats) bs[c.categoryName] = c.score;

    // まばたき（左右差が小さいときは揃えて半目を防ぐ）
    let l = remap(bs.eyeBlinkLeft, 0.3, 0.6);
    let r = remap(bs.eyeBlinkRight, 0.3, 0.6);
    if (Math.abs(l - r) < 0.3) l = r = Math.max(l, r);

    // 口（あいうえお）
    const t = this.exprTarget;
    let aa = remap(bs.jawOpen, 0.05, 0.45);
    let oh = remap(bs.mouthFunnel, 0.1, 0.45);
    let ou = remap(bs.mouthPucker, 0.35, 0.85) * (1 - aa * 0.5);
    let ee = remap(((bs.mouthStretchLeft ?? 0) + (bs.mouthStretchRight ?? 0)) / 2, 0.05, 0.35) * 0.6;
    const smile = ((bs.mouthSmileLeft ?? 0) + (bs.mouthSmileRight ?? 0)) / 2;
    let ih = remap(smile, 0.2, 0.7) * 0.4 * aa;
    // 合計が 1 を超えないように正規化（口が破綻しやすいため）
    const sum = aa + oh + ou + ee + ih;
    if (sum > 1) {
      aa /= sum; oh /= sum; ou /= sum; ee /= sum; ih /= sum;
    }
    const happy = this.enableHappy ? remap(smile, 0.45, 0.9) * 0.8 : 0;

    // happy は目の形も変えるので、まばたきと重ならないように抑える
    t.blinkLeft = l * (1 - happy);
    t.blinkRight = r * (1 - happy);
    Object.assign(t, { aa, oh, ou, ee, ih, happy });
  }

  // 毎フレーム呼ぶ：目標へ滑らかに近づける
  update(delta) {
    const kb = smoothK(CONFIG.smoothing.bone, delta);
    for (const [name, q] of this.targets) {
      const node = this.vrm.humanoid.getNormalizedBoneNode(name);
      if (node) node.quaternion.slerp(q, kb);
    }

    const ke = smoothK(CONFIG.smoothing.expression, delta);
    const em = this.vrm.expressionManager;
    for (const key of Object.keys(this.expr)) {
      this.expr[key] += (this.exprTarget[key] - this.expr[key]) * ke;
      if (em?.getExpression(key)) em.setValue(key, this.expr[key]);
    }

    if (this.vrm.lookAt) {
      this.gaze.yaw += (this.gazeTarget.yaw - this.gaze.yaw) * ke;
      this.gaze.pitch += (this.gazeTarget.pitch - this.gaze.pitch) * ke;
      this.vrm.lookAt.autoUpdate = true;
      this.vrm.lookAt.target = null;
      this.vrm.lookAt.yaw = this.gaze.yaw;
      this.vrm.lookAt.pitch = this.gaze.pitch;
    }
  }
}
