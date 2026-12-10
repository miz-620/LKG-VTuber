import { CONFIG } from './config.js';
import { Stage } from './scene.js';
import { Tracker } from './tracker.js';
import { AvatarRig } from './rig.js';

const $ = (id) => document.getElementById(id);
const setStatus = (msg) => ($('status').textContent = msg);

const stage = new Stage($('stage'), $('lkgHolder'));
const tracker = new Tracker();
window.__stage = stage; // デバッグ用
let rig = null;
let lastResult = null;

const opts = {
  enableBody: true,
  enableHands: true,
  overlay: true,
};

// ---------- モデル ----------
async function loadModel(url, label) {
  setStatus(`${label} を読み込み中…`);
  try {
    const vrm = await stage.loadVRM(url);
    rig = new AvatarRig(vrm);
    rig.enableHappy = $('optHappy').checked;
    window.__rig = rig; // デバッグ用（コンソールから参照）
    const ver = vrm.meta?.metaVersion === '0' ? 'VRM 0.x' : 'VRM 1.0';
    setStatus(`${label} を読み込みました（${ver}）`);
  } catch (e) {
    console.error(e);
    setStatus(`${label} を読み込めませんでした。VRM をドラッグ＆ドロップしてください。`);
  }
}

async function loadDefaultModel() {
  const res = await fetch(CONFIG.defaultModelUrl, { method: 'HEAD' }).catch(() => null);
  const isVrm = res && res.ok && !(res.headers.get('content-type') || '').includes('text/html');
  if (!isVrm) {
    setStatus('public/models/AvatarSample_A.vrm がありません。README を見て配置するか、VRM をドロップしてください。');
    return;
  }
  await loadModel(CONFIG.defaultModelUrl, 'AvatarSample_A');
}

function loadFile(file) {
  if (!file || !file.name.toLowerCase().endsWith('.vrm')) return;
  const url = URL.createObjectURL(file);
  loadModel(url, file.name).finally(() => URL.revokeObjectURL(url));
}

$('vrmFile').addEventListener('change', (e) => loadFile(e.target.files[0]));
window.addEventListener('dragover', (e) => { e.preventDefault(); document.body.classList.add('dragging'); });
window.addEventListener('dragleave', (e) => { if (e.relatedTarget === null) document.body.classList.remove('dragging'); });
window.addEventListener('drop', (e) => {
  e.preventDefault();
  document.body.classList.remove('dragging');
  loadFile(e.dataTransfer.files[0]);
});

// ---------- トラッキング ----------
$('startCam').addEventListener('click', async () => {
  $('startCam').disabled = true;
  try {
    if (!tracker.face) await tracker.init(setStatus);
    setStatus('カメラを起動中…');
    await tracker.startCamera($('video'));
    setStatus('トラッキング中');
  } catch (e) {
    console.error(e);
    setStatus(`開始できませんでした: ${e.message || e}`);
    $('startCam').disabled = false;
  }
});

tracker.onResult = (res) => {
  lastResult = res;
  if (rig) rig.applyTracking(res, opts);
  if (opts.overlay) drawOverlay(res);
};

stage.onBeforeRender = (delta) => {
  if (rig) rig.update(delta);
};

// ---------- オプション ----------
$('optBody').addEventListener('change', (e) => { opts.enableBody = tracker.enableBody = e.target.checked; });
$('optHands').addEventListener('change', (e) => { opts.enableHands = tracker.enableHands = e.target.checked; });
$('optLight').addEventListener('change', (e) => { tracker.lightMode = e.target.checked; });
$('optHappy').addEventListener('change', (e) => { if (rig) rig.enableHappy = e.target.checked; });
$('optOverlay').addEventListener('change', (e) => {
  opts.overlay = e.target.checked;
  if (!opts.overlay) clearOverlay();
});

// LKG スライダー
for (const key of ['targetY', 'targetDiam', 'targetZ', 'depthiness']) {
  const input = $(key);
  const label = $('v' + key.charAt(0).toUpperCase() + key.slice(1));
  const initial = stage.lkgConfig[key] ?? CONFIG.lkg[key];
  input.value = initial;
  label.textContent = Number(initial).toFixed(2);
  input.addEventListener('input', () => {
    const v = parseFloat(input.value);
    stage.setLkg(key, v);
    label.textContent = v.toFixed(2);
  });
}

// ---------- ランドマークの重ね描き ----------
const overlay = $('overlay');
const octx = overlay.getContext('2d');
function clearOverlay() { octx.clearRect(0, 0, overlay.width, overlay.height); }
function drawOverlay(res) {
  const { width, height } = res.imageSize;
  if (overlay.width !== width) { overlay.width = width; overlay.height = height; }
  clearOverlay();
  const dots = (lms, color, r, step = 1) => {
    if (!lms) return;
    octx.fillStyle = color;
    for (let i = 0; i < lms.length; i += step) {
      const p = lms[i];
      octx.fillRect(p.x * width - r / 2, p.y * height - r / 2, r, r);
    }
  };
  dots(res.face?.faceLandmarks?.[0], '#7fd6ff', 2, 3);
  dots(res.pose?.landmarks?.[0]?.slice(11, 17), '#ffcc66', 7);
  for (const h of res.hands?.landmarks || []) dots(h, '#9cff8f', 4);
}

// ---------- 表示 ----------
setInterval(() => {
  const dev = stage.getLkgDevice();
  const lkg = dev ? `LKG 検出: ${dev.serial}（${dev.views} 視点）` : 'LKG 未検出（Looking Glass Bridge を起動してください）';
  $('stats').textContent = `描画 ${stage.fps.toFixed(0)} fps / 推定 ${tracker.fps.toFixed(0)} fps\n${lkg}`;
}, 500);

loadDefaultModel();
