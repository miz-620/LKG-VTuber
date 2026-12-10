// 調整しやすい値をここに集めています。

const BASE = import.meta.env.BASE_URL;

export const CONFIG = {
  // 起動時に読み込むモデル（public/models/ に置く）
  defaultModelUrl: `${BASE}models/AvatarSample_A.vrm`,

  // MediaPipe（public/mediapipe/ に同梱）
  mediapipe: {
    wasmPath: `${BASE}mediapipe/wasm`,
    faceModel: `${BASE}mediapipe/face_landmarker.task`,
    poseModel: `${BASE}mediapipe/pose_landmarker_full.task`,
    handModel: `${BASE}mediapipe/hand_landmarker.task`,
    delegate: 'GPU', // 失敗したら自動で CPU にフォールバック
  },

  camera: { width: 640, height: 480, fps: 30 },

  // Looking Glass の初期値（実行中は UI のスライダーで変更可）
  // 単位はメートル。VRoid の標準体型（身長 約1.5〜1.6m）でバストアップになる値。
  lkg: {
    targetX: 0,
    targetY: 1.3,
    targetZ: 0,
    targetDiam: 1.0,
    fovy: (14 * Math.PI) / 180,
    depthiness: 1.0,
    // 視点数とキルト解像度は、Bridge から取得した LKG 本体の情報で自動的に決まる
  },

  // 動きの滑らかさ（0〜1、大きいほど追従が速くガタつきやすい）
  smoothing: {
    bone: 0.35,
    expression: 0.5,
  },
};
