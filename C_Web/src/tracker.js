// Webカメラ映像から 顔 / 体 / 手 のランドマークを推定する
import {
  FilesetResolver,
  FaceLandmarker,
  PoseLandmarker,
  HandLandmarker,
} from '@mediapipe/tasks-vision';
import { CONFIG } from './config.js';

async function createWithFallback(Cls, fileset, options) {
  try {
    return await Cls.createFromOptions(fileset, {
      ...options,
      baseOptions: { ...options.baseOptions, delegate: CONFIG.mediapipe.delegate },
    });
  } catch (e) {
    console.warn(`${Cls.name}: GPU で初期化できなかったので CPU で再試行します`, e);
    return await Cls.createFromOptions(fileset, {
      ...options,
      baseOptions: { ...options.baseOptions, delegate: 'CPU' },
    });
  }
}

export class Tracker {
  constructor() {
    this.video = null;
    this.face = null;
    this.pose = null;
    this.hand = null;
    this.enableBody = true;
    this.enableHands = true;
    this.lightMode = false; // 体と手を1フレームおきに推定する
    this.onResult = null; // (result) => void
    this.fps = 0;
    this._frame = 0;
    this._running = false;
    this._fpsCount = 0;
    this._fpsTime = performance.now();
  }

  async init(onProgress = () => {}) {
    const mp = CONFIG.mediapipe;
    onProgress('MediaPipe を読み込み中…');
    const fileset = await FilesetResolver.forVisionTasks(mp.wasmPath);

    onProgress('顔モデルを読み込み中…');
    this.face = await createWithFallback(FaceLandmarker, fileset, {
      baseOptions: { modelAssetPath: mp.faceModel },
      runningMode: 'VIDEO',
      numFaces: 1,
      outputFaceBlendshapes: true,
    });

    onProgress('体モデルを読み込み中…');
    this.pose = await createWithFallback(PoseLandmarker, fileset, {
      baseOptions: { modelAssetPath: mp.poseModel },
      runningMode: 'VIDEO',
      numPoses: 1,
    });

    onProgress('手モデルを読み込み中…');
    this.hand = await createWithFallback(HandLandmarker, fileset, {
      baseOptions: { modelAssetPath: mp.handModel },
      runningMode: 'VIDEO',
      numHands: 2,
    });
  }

  async startCamera(videoEl) {
    const { width, height, fps } = CONFIG.camera;
    const stream = await navigator.mediaDevices.getUserMedia({
      video: { width: { ideal: width }, height: { ideal: height }, frameRate: { ideal: fps } },
      audio: false,
    });
    videoEl.srcObject = stream;
    await videoEl.play();
    this.video = videoEl;
    this._running = true;
    this._schedule();
  }

  _schedule() {
    if (!this._running) return;
    const v = this.video;
    if ('requestVideoFrameCallback' in v) {
      v.requestVideoFrameCallback(() => this._step());
    } else {
      requestAnimationFrame(() => this._step());
    }
  }

  _step() {
    const v = this.video;
    if (v.readyState >= 2 && v.videoWidth > 0) {
      const now = performance.now();
      const doHeavy = !this.lightMode || this._frame % 2 === 0;
      const result = {
        time: now,
        imageSize: { width: v.videoWidth, height: v.videoHeight },
        face: this.face.detectForVideo(v, now),
        pose: null,
        hands: null,
      };
      if (this.enableBody && doHeavy) result.pose = this.pose.detectForVideo(v, now + 0.01);
      if (this.enableHands && doHeavy) result.hands = this.hand.detectForVideo(v, now + 0.02);
      this._frame++;
      this._countFps(now);
      if (this.onResult) this.onResult(result);
    }
    this._schedule();
  }

  _countFps(now) {
    this._fpsCount++;
    if (now - this._fpsTime >= 1000) {
      this.fps = (this._fpsCount * 1000) / (now - this._fpsTime);
      this._fpsCount = 0;
      this._fpsTime = now;
    }
  }
}
