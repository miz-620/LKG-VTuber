// three.js のシーン、VRM の読み込み、Looking Glass への出力
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { VRButton } from 'three/addons/webxr/VRButton.js';
import { VRMLoaderPlugin, VRMUtils } from '@pixiv/three-vrm';
import { LookingGlassWebXRPolyfill, LookingGlassConfig } from '@lookingglass/webxr';
import { CONFIG } from './config.js';

export class Stage {
  constructor(container, lkgButtonHolder) {
    this.container = container;
    this.vrm = null;
    this.onBeforeRender = null; // (delta) => void
    this.fps = 0;

    // Looking Glass の WebXR ポリフィル（VRButton より先に作る）
    const lkg = CONFIG.lkg;
    this.lkgPolyfill = new LookingGlassWebXRPolyfill({
      targetX: lkg.targetX,
      targetY: lkg.targetY,
      targetZ: lkg.targetZ,
      targetDiam: lkg.targetDiam,
      fovy: lkg.fovy,
      depthiness: lkg.depthiness,
    });
    this.lkgConfig = LookingGlassConfig;

    // 新しい three.js は Chrome ネイティブの XRWebGLBinding を使おうとするが、
    // ポリフィルのセッションには使えず「ENTER LOOKING GLASS」が失敗する。
    // レンダラー生成前に隠して、従来の XRWebGLLayer 経路を使わせる。
    // ポリフィルは Chrome の「ウィンドウの管理と配置」権限で LKG 画面を探し、
    // 見つかればそこへ直接ウィンドウを開く。権限が拒否されると何も起きなくなるので、
    // 失敗時は「小窓を開いて手動で移動」にフォールバックさせる。
    if ('getScreenDetails' in window) {
      const original = window.getScreenDetails.bind(window);
      window.getScreenDetails = async () => {
        try {
          return await original();
        } catch (e) {
          console.warn('画面情報を取得できなかったので、小窓を開きます', e);
          return { screens: [] };
        }
      };
    }

    try {
      delete window.XRWebGLBinding;
      if (typeof window.XRWebGLBinding !== 'undefined') window.XRWebGLBinding = undefined;
    } catch (e) {
      console.warn('XRWebGLBinding を無効化できませんでした', e);
    }

    const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false, preserveDrawingBuffer: false });
    renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.xr.enabled = true;
    container.appendChild(renderer.domElement);
    this.renderer = renderer;

    const scene = new THREE.Scene();
    scene.background = new THREE.Color(0x0b0b12);
    this.scene = scene;

    // ブラウザ内プレビュー用カメラ（LKG 表示中は LKG 側のカメラが使われる）
    this.camera = new THREE.PerspectiveCamera(30, 1, 0.05, 50);
    this.updatePreviewCamera();

    const key = new THREE.DirectionalLight(0xffffff, Math.PI * 0.9);
    key.position.set(0.6, 2.0, 1.5);
    scene.add(key);
    scene.add(new THREE.AmbientLight(0xffffff, 0.5));

    // 足元の目安（LKG で奥行きの基準になる）
    const floor = new THREE.Mesh(
      new THREE.CircleGeometry(0.6, 48),
      new THREE.MeshBasicMaterial({ color: 0x23233a, transparent: true, opacity: 0.6 })
    );
    floor.rotation.x = -Math.PI / 2;
    scene.add(floor);

    // 「Enter Looking Glass」ボタン
    // ポリフィルは <body> 直下に追加された id="VRButton" を探して表示を書き換えるので、
    // いったん body に置いてからパネルへ移す
    const btn = VRButton.createButton(renderer);
    btn.classList.add('lkg-button');
    setTimeout(() => {
      document.body.appendChild(btn);
      setTimeout(() => lkgButtonHolder.appendChild(btn), 300);
    }, 300);

    window.addEventListener('resize', () => this.resize());
    this.resize();

    this._last = performance.now();
    this._fpsCount = 0;
    this._fpsTime = performance.now();
    renderer.setAnimationLoop(() => this._loop());
  }

  // LKG の注視点設定に合わせてプレビューのカメラを置く
  updatePreviewCamera() {
    const c = this.lkgConfig;
    const fov = c.fovy ?? CONFIG.lkg.fovy;
    const diam = c.targetDiam ?? CONFIG.lkg.targetDiam;
    const target = new THREE.Vector3(c.targetX ?? 0, c.targetY ?? CONFIG.lkg.targetY, c.targetZ ?? 0);
    const dist = diam / 2 / Math.tan(fov / 2);
    this.camera.fov = THREE.MathUtils.radToDeg(fov);
    this.camera.position.set(target.x, target.y, target.z + dist);
    this.camera.lookAt(target);
    this.camera.updateProjectionMatrix();
  }

  // Bridge 経由で LKG 本体を認識できているか
  getLkgDevice() {
    const serial = this.lkgConfig.calibration?.serial;
    return serial ? { serial, views: this.lkgConfig.numViews } : null;
  }

  setLkg(key, value) {
    this.lkgConfig[key] = value;
    this.updatePreviewCamera();
  }

  resize() {
    const w = this.container.clientWidth;
    const h = this.container.clientHeight;
    if (this.renderer.xr.isPresenting) return;
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
  }

  async loadVRM(url) {
    const loader = new GLTFLoader();
    loader.register((parser) => new VRMLoaderPlugin(parser));
    const gltf = await loader.loadAsync(url);
    const vrm = gltf.userData.vrm;
    if (!vrm) throw new Error('VRM ファイルではありません');

    VRMUtils.removeUnnecessaryVertices(gltf.scene);
    VRMUtils.combineSkeletons?.(gltf.scene);
    VRMUtils.rotateVRM0(vrm); // VRM0 を +Z 向き（カメラ向き）にそろえる
    vrm.scene.traverse((o) => {
      o.frustumCulled = false; // LKG は視点が左右に振れるので切らない
    });

    if (this.vrm) {
      this.scene.remove(this.vrm.scene);
      VRMUtils.deepDispose(this.vrm.scene);
    }
    this.vrm = vrm;
    this.scene.add(vrm.scene);
    vrm.springBoneManager?.reset();
    return vrm;
  }

  _resyncTextureUnits() {
    const gl = this.renderer.getContext();
    const state = this.renderer.state;
    if (this._maxUnits === undefined) this._maxUnits = gl.getParameter(gl.MAX_COMBINED_TEXTURE_IMAGE_UNITS);
    for (let i = 0; i < this._maxUnits; i++) {
      state.activeTexture(gl.TEXTURE0 + i);
      state.unbindTexture();
    }
  }

  _loop() {
    const t = performance.now();
    const delta = Math.min((t - this._last) / 1000, 0.1);
    this._last = t;
    if (this.onBeforeRender) this.onBeforeRender(delta);
    if (this.vrm) this.vrm.update(delta);
    // LKG ポリフィルは毎フレーム終わりに WebGL の状態（テクスチャの割り当て）を書き換えるため、
    // three.js が覚えている状態とずれて、スキンメッシュ（VRM 本体）が描けなくなる。
    // 描画前に three.js 側の状態キャッシュをリセットして整合させる。
    if (this.renderer.xr.isPresenting) this._resyncTextureUnits();
    this.renderer.render(this.scene, this.camera);

    this._fpsCount++;
    const now = performance.now();
    if (now - this._fpsTime >= 1000) {
      this.fps = (this._fpsCount * 1000) / (now - this._fpsTime);
      this._fpsCount = 0;
      this._fpsTime = now;
    }
  }
}
