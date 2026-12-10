using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace LKGVTuber
{
    /// <summary>
    /// MediaPipe の推定結果から、VRM の ControlRig（正規化ボーン）と表情・視線を動かす。
    ///
    /// 座標の考え方
    /// - ControlRig のボーンは T ポーズで回転がすべて単位行列（ワールド軸にそろっている）。
    /// - アバターは原点で +Z を向いて立つ（LKG のカメラは +Z 側からこちらを見る）。
    /// - MediaPipe の座標 (x: 画像右, y: 下, z: 奥) を (x, -y, -z) に写すと、
    ///   鏡に映したような動き（演者の右手 → アバターの左手）になる。
    /// - 各ボーンの「目標の向き（ルート空間）」を親から順に求め、ローカル回転に直して滑らかに追従させる。
    /// </summary>
    public sealed class VrmAvatarDriver
    {
        public bool EnableBody = true;
        public bool EnableHands = true;
        public bool EnableHappy = true;
        public bool SwapBlinkLeftRight = false;
        public float BoneSmoothing = 0.35f;       // 0..1（大きいほど機敏）
        public float ExpressionSmoothing = 0.5f;

        readonly Vrm10Instance _vrm;
        readonly Transform _root;
        readonly Dictionary<HumanBodyBones, Transform> _bones = new Dictionary<HumanBodyBones, Transform>();
        readonly Dictionary<HumanBodyBones, HumanBodyBones> _parent = new Dictionary<HumanBodyBones, HumanBodyBones>();
        readonly Dictionary<HumanBodyBones, Vector3> _restPos = new Dictionary<HumanBodyBones, Vector3>();
        readonly List<HumanBodyBones> _order = new List<HumanBodyBones>();      // 親 → 子 の順
        readonly Dictionary<HumanBodyBones, Quaternion> _target = new Dictionary<HumanBodyBones, Quaternion>(); // ルート空間の目標
        readonly Dictionary<HumanBodyBones, Quaternion> _localTarget = new Dictionary<HumanBodyBones, Quaternion>();
        readonly Transform _lookTarget;

        Quaternion _headNeutralInv = Quaternion.identity;
        bool _needCalibrate = true;
        float _lastFaceTime = -10, _lastPoseTime = -10;
        readonly float[] _lastHandTime = { -10, -10 }; // [0]=アバター右手, [1]=アバター左手
        Vector3 _gazeLocal = Vector3.forward, _gazeLocalTarget = Vector3.forward;

        static readonly ExpressionKey[] ExprKeys =
        {
            ExpressionKey.BlinkLeft, ExpressionKey.BlinkRight, ExpressionKey.Aa, ExpressionKey.Ih,
            ExpressionKey.Ou, ExpressionKey.Ee, ExpressionKey.Oh, ExpressionKey.Happy,
        };
        readonly float[] _expr = new float[8];
        readonly float[] _exprTarget = new float[8];

        static readonly HumanBodyBones[] Fingers =
        {
            HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftMiddleProximal,
            HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftLittleProximal,
        };
        // MediaPipe Hand のランドマーク番号（根本 → 先端）
        static readonly int[][] FingerLandmarks =
        {
            new[] { 1, 2, 3, 4 }, new[] { 5, 6, 7, 8 }, new[] { 9, 10, 11, 12 }, new[] { 13, 14, 15, 16 }, new[] { 17, 18, 19, 20 },
        };

        public VrmAvatarDriver(Vrm10Instance vrm)
        {
            _vrm = vrm;
            _root = vrm.transform;

            var rig = vrm.Runtime.ControlRig;
            var byTransform = new Dictionary<Transform, HumanBodyBones>();
            foreach (var kv in rig.Bones)
            {
                _bones[kv.Key] = kv.Value.ControlBone;
                byTransform[kv.Value.ControlBone] = kv.Key;
                _restPos[kv.Key] = _root.InverseTransformPoint(kv.Value.ControlBone.position);
            }
            foreach (var kv in _bones)
            {
                for (var p = kv.Value.parent; p != null; p = p.parent)
                {
                    if (byTransform.TryGetValue(p, out var pb)) { _parent[kv.Key] = pb; break; }
                }
            }
            // 親 → 子の順に並べる
            var depth = new Dictionary<HumanBodyBones, int>();
            int Depth(HumanBodyBones b)
            {
                if (depth.TryGetValue(b, out var d)) return d;
                d = _parent.TryGetValue(b, out var p) ? Depth(p) + 1 : 0;
                depth[b] = d;
                return d;
            }
            _order.AddRange(_bones.Keys);
            _order.Sort((a, b) => Depth(a).CompareTo(Depth(b)));
            foreach (var b in _order) _localTarget[b] = Quaternion.identity;

            // 視線の注視点
            _lookTarget = new GameObject("LookAt Target").transform;
            _lookTarget.SetParent(_root, false);
            _lookTarget.localPosition = new Vector3(0, 1.4f, 2f);
            vrm.LookAtTargetType = VRM10ObjectLookAt.LookAtTargetTypes.SpecifiedTransform;
            vrm.LookAtTarget = _lookTarget;
        }

        public void RequestCalibration() => _needCalibrate = true;

        // ================= 毎フレーム =================

        public void Update(FaceResult face, PoseResult pose, HandsResult hands, float imageAspect, float dt)
        {
            float now = Time.time;
            _target.Clear();

            // ---- 胴体 ----
            if (EnableBody && pose != null && pose.visibility[11] > 0.5f && pose.visibility[12] > 0.5f)
            {
                _lastPoseTime = now;
                SolveTorso(pose);
            }

            // ---- 頭 ----
            if (face != null && face.landmarks.Length >= 478)
            {
                _lastFaceTime = now;
                SolveHead(face, imageAspect);
                SolveExpressions(face.blendshapes);
                SolveGaze(face, imageAspect);
            }
            else if (now - _lastFaceTime > 0.5f)
            {
                for (int i = 0; i < _exprTarget.Length; i++) _exprTarget[i] = 0;
                _gazeLocalTarget = Vector3.forward;
            }

            // ---- 腕・手 ----
            bool bodyOk = EnableBody && pose != null && now - _lastPoseTime < 0.5f;
            HandData handForRight = null, handForLeft = null;
            if (EnableHands && hands != null) AssignHands(hands, pose, out handForRight, out handForLeft);
            SolveArm(true, bodyOk ? pose : null, handForRight, now);
            SolveArm(false, bodyOk ? pose : null, handForLeft, now);

            ApplyBones(dt);
            ApplyExpressions(dt);
        }

        // ================= ソルバー =================

        static Vector3 W(Vector3 p) => new Vector3(p.x, -p.y, -p.z);                    // メートル座標 → アバター空間
        static Vector3 I(Vector3 p, float aspect) => new Vector3(p.x * aspect, -p.y, -p.z * aspect); // 正規化画像座標 → アバター空間

        void SolveTorso(PoseResult pose)
        {
            // 演者の左肩(11) → 右肩(12) の逆向きが、鏡写しのアバターの「右」方向
            var right = (W(pose.world[11]) - W(pose.world[12])).normalized;
            float yaw = Mathf.Atan2(-right.z, right.x) * Mathf.Rad2Deg;
            float roll = Mathf.Asin(Mathf.Clamp(right.y, -1, 1)) * Mathf.Rad2Deg;
            yaw = Mathf.Clamp(yaw, -35, 35);
            roll = Mathf.Clamp(roll, -20, 20);
            var spine = Quaternion.AngleAxis(yaw * 0.5f, Vector3.up) * Quaternion.AngleAxis(roll * 0.5f, Vector3.forward);
            var chest = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(roll, Vector3.forward);
            Set(HumanBodyBones.Spine, spine);
            Set(HumanBodyBones.Chest, chest);
        }

        void SolveHead(FaceResult face, float aspect)
        {
            var f = face.landmarks;
            var up = I(f[10], aspect) - I(f[152], aspect);      // あご → 額
            var right = I(f[454], aspect) - I(f[234], aspect);  // 画像の左頬 → 右頬（= アバターの右方向）
            var fwd = Vector3.Cross(right, up);
            if (fwd.sqrMagnitude < 1e-8f || up.sqrMagnitude < 1e-8f) return;
            var raw = Quaternion.LookRotation(fwd, up);

            if (_needCalibrate)
            {
                _headNeutralInv = Quaternion.Inverse(raw);
                _needCalibrate = false;
            }
            var head = raw * _headNeutralInv;
            // 首が折れないように 60 度までに制限
            head.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180) angle -= 360;
            if (Mathf.Abs(angle) > 60) head = Quaternion.AngleAxis(Mathf.Sign(angle) * 60, axis);

            var chest = Resolve(HumanBodyBones.Neck, parentOnly: true);
            Set(HumanBodyBones.Neck, Quaternion.Slerp(chest, head, 0.5f));
            Set(HumanBodyBones.Head, head);
        }

        void SolveGaze(FaceResult face, float aspect)
        {
            var f = face.landmarks;
            // 2 つの虹彩中心 (468, 473) を、近いほうの目に割り当てる
            Vector3 irisA = f[468], irisB = f[473];
            Vector3 eye1 = (f[33] + f[133]) * 0.5f, eye2 = (f[362] + f[263]) * 0.5f;
            if ((irisA - eye1).sqrMagnitude > (irisB - eye1).sqrMagnitude) (irisA, irisB) = (irisB, irisA);
            float h1 = Ratio(irisA, f[33], f[133]), h2 = Ratio(irisB, f[362], f[263]);
            float v1 = Ratio(irisA, f[159], f[145]), v2 = Ratio(irisB, f[386], f[374]);
            float h = ((h1 + h2) * 0.5f - 0.5f);   // + : 画像の右（= アバターの右）を見ている
            float v = ((v1 + v2) * 0.5f - 0.5f);   // + : 下を見ている
            if (Mathf.Abs(h) < 0.03f) h = 0;
            if (Mathf.Abs(v) < 0.05f) v = 0;
            _gazeLocalTarget = new Vector3(Mathf.Clamp(h * 2.0f, -0.5f, 0.5f), Mathf.Clamp(-v * 1.2f, -0.35f, 0.35f), 1f).normalized;
        }

        static float Ratio(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float len2 = ab.x * ab.x + ab.y * ab.y;
            if (len2 < 1e-10f) return 0.5f;
            return Mathf.Clamp01(((p.x - a.x) * ab.x + (p.y - a.y) * ab.y) / len2);
        }

        void SolveExpressions(Dictionary<string, float> bs)
        {
            float G(string k) => bs != null && bs.TryGetValue(k, out var v) ? v : 0f;
            float Remap(float v, float min, float max) => Mathf.Clamp01((v - min) / (max - min));

            // まばたき（左右差が小さいときは揃えて半目を防ぐ）
            float l = Remap(G("eyeBlinkLeft"), 0.3f, 0.6f);
            float r = Remap(G("eyeBlinkRight"), 0.3f, 0.6f);
            if (Mathf.Abs(l - r) < 0.3f) l = r = Mathf.Max(l, r);
            if (SwapBlinkLeftRight) (l, r) = (r, l);

            // 口（あいうえお）
            float aa = Remap(G("jawOpen"), 0.05f, 0.45f);
            float oh = Remap(G("mouthFunnel"), 0.1f, 0.45f);
            float ou = Remap(G("mouthPucker"), 0.35f, 0.85f) * (1 - aa * 0.5f);
            float ee = Remap((G("mouthStretchLeft") + G("mouthStretchRight")) * 0.5f, 0.05f, 0.35f) * 0.6f;
            float smile = (G("mouthSmileLeft") + G("mouthSmileRight")) * 0.5f;
            float ih = Remap(smile, 0.2f, 0.7f) * 0.4f * aa;
            float sum = aa + oh + ou + ee + ih;
            if (sum > 1) { aa /= sum; oh /= sum; ou /= sum; ee /= sum; ih /= sum; }
            float happy = EnableHappy ? Remap(smile, 0.45f, 0.9f) * 0.8f : 0f;

            _exprTarget[0] = l * (1 - happy);
            _exprTarget[1] = r * (1 - happy);
            _exprTarget[2] = aa;
            _exprTarget[3] = ih;
            _exprTarget[4] = ou;
            _exprTarget[5] = ee;
            _exprTarget[6] = oh;
            _exprTarget[7] = happy;
        }

        /// <summary>検出した手を、アバターの右手 / 左手に割り当てる（演者の左手 → アバターの右手）。</summary>
        static void AssignHands(HandsResult hands, PoseResult pose, out HandData forRight, out HandData forLeft)
        {
            forRight = forLeft = null;
            foreach (var h in hands.hands)
            {
                if (h.world == null || h.world.Length < 21) continue;
                bool avatarRight;
                if (pose != null)
                {
                    var w = h.image[0];
                    float dl = (new Vector2(w.x, w.y) - new Vector2(pose.image[15].x, pose.image[15].y)).sqrMagnitude; // 演者の左手首
                    float dr = (new Vector2(w.x, w.y) - new Vector2(pose.image[16].x, pose.image[16].y)).sqrMagnitude; // 演者の右手首
                    avatarRight = dl < dr;
                }
                else
                {
                    // ラベルは鏡像前提なので、反転していない映像では "Right" = 演者の左手
                    if (h.handedness != "Right" && h.handedness != "Left") continue;
                    avatarRight = h.handedness == "Right";
                }
                if (avatarRight) forRight ??= h; else forLeft ??= h;
            }
        }

        void SolveArm(bool avatarRight, PoseResult pose, HandData hand, float now)
        {
            int s = avatarRight ? 11 : 12, e = avatarRight ? 13 : 14, w = avatarRight ? 15 : 16;
            var upper = avatarRight ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm;
            var lower = avatarRight ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm;
            var handBone = avatarRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            float side = avatarRight ? 1 : -1;

            Vector3 upperDir, lowerDir;
            if (pose != null && pose.visibility[e] > 0.5f && pose.visibility[w] > 0.4f)
            {
                upperDir = (W(pose.world[e]) - W(pose.world[s])).normalized;
                lowerDir = (W(pose.world[w]) - W(pose.world[e])).normalized;
            }
            else
            {
                // 見えないときは腕を下ろした待機ポーズ
                upperDir = new Vector3(0.25f * side, -1f, 0.05f).normalized;
                lowerDir = new Vector3(0.12f * side, -1f, 0.2f).normalized;
            }
            Aim(upper, lower, upperDir);
            Aim(lower, handBone, lowerDir);

            int hi = avatarRight ? 0 : 1;
            if (hand != null)
            {
                _lastHandTime[hi] = now;
                SolveHand(avatarRight, hand);
            }
            else if (now - _lastHandTime[hi] < 0.3f)
            {
                // 一瞬見失っただけなら直前の形を保つ
                KeepPreviousHand(avatarRight);
            }
            // それ以外は親に従う（= 脱力）
        }

        void SolveHand(bool avatarRight, HandData hand)
        {
            var hw = hand.world;
            var handBone = avatarRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            var lower = avatarRight ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm;
            var middle = Mirror(HumanBodyBones.LeftMiddleProximal, avatarRight);
            var index = Mirror(HumanBodyBones.LeftIndexProximal, avatarRight);
            var little = Mirror(HumanBodyBones.LeftLittleProximal, avatarRight);
            if (!_bones.ContainsKey(handBone) || !_bones.ContainsKey(middle)) return;

            // 手の向き：手首 → 中指の付け根 と、小指 → 人差し指 の付け根（親指側）で決める
            var f = W(hw[9]) - W(hw[0]);
            var t = W(hw[5]) - W(hw[17]);
            var restF = RestDir(handBone, middle);
            var restT = (_bones.ContainsKey(index) && _bones.ContainsKey(little))
                ? (_restPos[index] - _restPos[little]).normalized : Vector3.forward;
            if (f.sqrMagnitude < 1e-8f || t.sqrMagnitude < 1e-8f) return;
            var rot = Quaternion.LookRotation(f, t) * Quaternion.Inverse(Quaternion.LookRotation(restF, restT));

            // 手首が折れすぎないよう前腕に対して 80 度までに制限
            var forearm = Resolve(lower);
            var local = Quaternion.Inverse(forearm) * rot;
            local.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180) angle -= 360;
            if (Mathf.Abs(angle) > 80) local = Quaternion.AngleAxis(Mathf.Sign(angle) * 80, axis);
            Set(handBone, forearm * local);

            // 指：各関節を次の関節の方向へ向ける
            for (int i = 0; i < Fingers.Length; i++)
            {
                var b0 = Mirror(Fingers[i], avatarRight);
                var b1 = b0 + 1;   // HumanBodyBones は Proximal, Intermediate, Distal の順に並んでいる
                var b2 = b0 + 2;
                var lm = FingerLandmarks[i];
                Aim(b0, b1, W(hw[lm[1]]) - W(hw[lm[0]]));
                Aim(b1, b2, W(hw[lm[2]]) - W(hw[lm[1]]));
                AimDistal(b2, b1, W(hw[lm[3]]) - W(hw[lm[2]]));
            }
        }

        void KeepPreviousHand(bool avatarRight)
        {
            var handBone = avatarRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            KeepLocal(handBone);
            for (int i = 0; i < Fingers.Length; i++)
            {
                var b0 = Mirror(Fingers[i], avatarRight);
                KeepLocal(b0); KeepLocal(b0 + 1); KeepLocal(b0 + 2);
            }
        }

        void KeepLocal(HumanBodyBones b)
        {
            if (!_bones.ContainsKey(b)) return;
            var parent = _parent.TryGetValue(b, out var p) ? Resolve(p) : Quaternion.identity;
            Set(b, parent * _localTarget[b]);
        }

        static HumanBodyBones Mirror(HumanBodyBones leftBone, bool toRight)
            => toRight ? leftBone + (HumanBodyBones.RightThumbProximal - HumanBodyBones.LeftThumbProximal) : leftBone;

        // ================= 回転のユーティリティ =================

        Vector3 RestDir(HumanBodyBones from, HumanBodyBones to)
            => (_restPos.TryGetValue(to, out var b) && _restPos.TryGetValue(from, out var a)) ? (b - a).normalized : Vector3.zero;

        /// <summary>bone を、子 child の方向が dir を向くように回す（ねじれは最小）。</summary>
        void Aim(HumanBodyBones bone, HumanBodyBones child, Vector3 dir)
        {
            if (!_bones.ContainsKey(bone) || dir.sqrMagnitude < 1e-10f) return;
            var rest = RestDir(bone, child);
            if (rest == Vector3.zero) return;
            var parent = _parent.TryGetValue(bone, out var p) ? Resolve(p) : Quaternion.identity;
            var current = parent * rest;
            Set(bone, Quaternion.FromToRotation(current, dir.normalized) * parent);
        }

        /// <summary>末端ボーン用。自分の子が無いので、親 → 自分 の向きを基準にする。</summary>
        void AimDistal(HumanBodyBones bone, HumanBodyBones parentBone, Vector3 dir)
        {
            if (!_bones.ContainsKey(bone) || dir.sqrMagnitude < 1e-10f) return;
            var rest = RestDir(parentBone, bone);
            if (rest == Vector3.zero) return;
            var parent = _parent.TryGetValue(bone, out var p) ? Resolve(p) : Quaternion.identity;
            Set(bone, Quaternion.FromToRotation(parent * rest, dir.normalized) * parent);
        }

        void Set(HumanBodyBones bone, Quaternion rootSpace)
        {
            if (_bones.ContainsKey(bone)) _target[bone] = rootSpace;
        }

        /// <summary>このフレームで決まったルート空間の回転。未指定のボーンは親に従う。</summary>
        Quaternion Resolve(HumanBodyBones bone, bool parentOnly = false)
        {
            if (parentOnly)
                return _parent.TryGetValue(bone, out var pp) ? Resolve(pp) : Quaternion.identity;
            if (_target.TryGetValue(bone, out var q)) return q;
            var r = _parent.TryGetValue(bone, out var p) ? Resolve(p) : Quaternion.identity;
            _target[bone] = r;
            return r;
        }

        void ApplyBones(float dt)
        {
            float k = 1 - Mathf.Pow(1 - Mathf.Clamp(BoneSmoothing, 0.01f, 1f), dt * 60f);
            foreach (var b in _order)
            {
                var rs = Resolve(b);
                var parent = _parent.TryGetValue(b, out var p) ? Resolve(p) : Quaternion.identity;
                var local = Quaternion.Inverse(parent) * rs;
                _localTarget[b] = local;
                var t = _bones[b];
                t.localRotation = Quaternion.Slerp(t.localRotation, local, k);
            }
        }

        void ApplyExpressions(float dt)
        {
            float k = 1 - Mathf.Pow(1 - Mathf.Clamp(ExpressionSmoothing, 0.01f, 1f), dt * 60f);
            var expression = _vrm.Runtime.Expression;
            for (int i = 0; i < ExprKeys.Length; i++)
            {
                _expr[i] += (_exprTarget[i] - _expr[i]) * k;
                expression.SetWeight(ExprKeys[i], _expr[i]);
            }

            _gazeLocal = Vector3.Slerp(_gazeLocal, _gazeLocalTarget, k);
            if (_bones.TryGetValue(HumanBodyBones.Head, out var head))
            {
                _lookTarget.position = head.position + head.rotation * (_gazeLocal * 2f);
            }
        }
    }
}
