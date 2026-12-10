using System;
using System.IO;
using UniVRM10;
using UnityEngine;

namespace LKGVTuber
{
    /// <summary>
    /// アプリ全体のつなぎ込み：VRM の読み込み、Webカメラ、トラッキング、操作パネル、LKG の表示範囲。
    /// 操作パネルはメインモニター（Display 1）、ホログラムは LKG（Display 2）に出る。
    /// </summary>
    public sealed class VTuberApp : MonoBehaviour
    {
        [Header("モデル")]
        [Tooltip("StreamingAssets からの相対パス、または絶対パス")]
        public string modelPath = "models/AvatarSample_A.vrm";

        [Header("Webカメラ")]
        public int cameraWidth = 640;
        public int cameraHeight = 480;
        public int cameraFps = 30;

        [Header("Looking Glass の表示範囲")]
        [Tooltip("注視点の高さ（m）")] public float focusHeight = 1.3f;
        [Tooltip("表示範囲の大きさ（Hologram Container のスケール）")] public float viewSize = 0.5f;
        [Tooltip("注視点の前後（m）。+ でアバターより手前")] public float focusDepth = 0f;

        Vrm10Instance _vrm;
        VrmAvatarDriver _driver;
        MediaPipeTracker _tracker;
        WebCamTexture _webcam;
        Color32[] _pixels;
        int _cameraIndex;
        MultiviewContainer _container;

        string _status = "起動中…";
        bool _showPanel = true;
        string _modelPathInput;
        Vector2 _scroll;
        float _renderFps, _fpsTimer;
        int _fpsFrames;
        Texture2D _bg;

        void Start()
        {
            Application.runInBackground = true;
            _modelPathInput = modelPath;
            _container = FindAnyObjectByType<MultiviewContainer>();
            ApplyContainer();
            _bg = new Texture2D(1, 1);
            _bg.SetPixel(0, 0, new Color(0.08f, 0.08f, 0.11f, 1));
            _bg.Apply();

            LoadAvatar(ResolveModelPath(modelPath));

            try
            {
                _tracker = new MediaPipeTracker();
                _tracker.Initialize(Path.Combine(Application.streamingAssetsPath, "mediapipe"));
                StartCamera(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _status = "MediaPipe の初期化に失敗しました: " + e.Message;
            }
        }

        const string MToonShaderName = "VRM10/Universal Render Pipeline/MToon10";
        const string LkgMToonShaderName = "LKGVTuber/MToon10 (LKG)";

        /// <summary>
        /// UniVRM の MToon は LKG の多視点描画（1 回の描画で全視点を描く）に乗らず 1〜2 視点しか描かれないので、
        /// 同じ見た目で LKG に対応させたシェーダーに差し替える。
        /// </summary>
        static int UseLkgMToon(Vrm10Instance vrm)
        {
            var lkg = Shader.Find(LkgMToonShaderName);
            if (lkg == null)
            {
                Debug.LogWarning($"[LKG VTuber] {LkgMToonShaderName} が見つかりません");
                return 0;
            }
            int count = 0;
            foreach (var r in vrm.GetComponentsInChildren<Renderer>(true))
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null || m.shader.name != MToonShaderName) continue;
                    int queue = m.renderQueue;
                    m.shader = lkg;
                    m.renderQueue = queue;
                    count++;
                }
            }
            return count;
        }

        static string ResolveModelPath(string path)
            => Path.IsPathRooted(path) ? path : Path.Combine(Application.streamingAssetsPath, path);

        async void LoadAvatar(string path)
        {
            if (!File.Exists(path))
            {
                _status = $"モデルが見つかりません: {path}";
                return;
            }
            _status = "モデルを読み込み中…";
            try
            {
                var vrm = await Vrm10.LoadPathAsync(path, canLoadVrm0X: true);
                if (vrm == null)
                {
                    _status = "モデルを読み込めませんでした（VRM ではない可能性があります）";
                    return;
                }
                if (_vrm != null) Destroy(_vrm.gameObject);
                _vrm = vrm;
                _vrm.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                int swapped = UseLkgMToon(_vrm);
                _driver = new VrmAvatarDriver(_vrm);
                _status = $"モデルを読み込みました: {Path.GetFileName(path)}（LKG 対応 MToon に置き換え: {swapped} 材質）";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _status = "モデルの読み込みに失敗しました: " + e.Message;
            }
        }

        void StartCamera(int index)
        {
            var devices = WebCamTexture.devices;
            if (devices.Length == 0)
            {
                _status = "Webカメラが見つかりません";
                return;
            }
            _cameraIndex = (index % devices.Length + devices.Length) % devices.Length;
            if (_webcam != null) _webcam.Stop();
            _webcam = new WebCamTexture(devices[_cameraIndex].name, cameraWidth, cameraHeight, cameraFps);
            _webcam.Play();
            _driver?.RequestCalibration();
        }

        void Update()
        {
            // ---- Webカメラ → 推定 ----
            if (_webcam != null && _webcam.isPlaying && _webcam.didUpdateThisFrame && _webcam.width > 16 && _tracker != null)
            {
                int n = _webcam.width * _webcam.height;
                if (_pixels == null || _pixels.Length != n) _pixels = new Color32[n];
                _webcam.GetPixels32(_pixels);
                _tracker.PushFrame(_pixels, _webcam.width, _webcam.height);
            }

            // ---- 推定結果 → アバター ----
            if (_driver != null && _tracker != null && _webcam != null && _webcam.height > 0)
            {
                float aspect = (float)_webcam.width / _webcam.height;
                _driver.Update(_tracker.LatestFace, _tracker.LatestPose, _tracker.LatestHands, aspect, Time.deltaTime);
            }

            // ---- ショートカット ----
            if (KeyDown(KeyCode.R)) _driver?.RequestCalibration();
            if (KeyDown(KeyCode.H)) _showPanel = !_showPanel;

            _fpsFrames++;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 0.5f)
            {
                _renderFps = _fpsFrames / _fpsTimer;
                _fpsFrames = 0;
                _fpsTimer = 0;
            }
        }

        // 新旧どちらの入力方式の設定でも動くようにする
        static bool KeyDown(KeyCode key)
        {
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return false;
            return key switch
            {
                KeyCode.R => kb.rKey.wasPressedThisFrame,
                KeyCode.H => kb.hKey.wasPressedThisFrame,
                _ => false,
            };
#else
            return Input.GetKeyDown(key);
#endif
        }

        void ApplyContainer()
        {
            if (_container == null) return;
            var t = _container.transform;
            t.SetPositionAndRotation(new Vector3(0, focusHeight, focusDepth), Quaternion.Euler(0, 180, 0));
            t.localScale = Vector3.one * Mathf.Max(0.05f, viewSize);
        }

        void OnDestroy()
        {
            _tracker?.Dispose();
            _tracker = null;
            if (_webcam != null) _webcam.Stop();
        }

        // ================= 操作パネル（Display 1） =================

        void OnGUI()
        {
            // Display 1 にはカメラが無いので、背景を自前で塗る
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _bg);
            if (!_showPanel)
            {
                GUI.Label(new Rect(10, 10, 400, 24), "H キーでパネルを表示");
                return;
            }

            float w = 340;
            GUILayout.BeginArea(new Rect(10, 10, w, Screen.height - 20), GUI.skin.box);
            _scroll = GUILayout.BeginScrollView(_scroll);

            GUILayout.Label("<b>LKG VTuber（A案 Unity版）</b>", Rich());
            GUILayout.Label(_status, Wrap());
            if (_tracker != null)
            {
                GUILayout.Label($"描画 {_renderFps:0} fps / 推定 顔 {_tracker.FaceFps:0} ・体 {_tracker.PoseFps:0} ・手 {_tracker.HandFps:0} fps");
                GUILayout.Label($"検出: 顔 {Mark(_tracker.LatestFace != null)} 体 {Mark(_tracker.LatestPose != null)} 手 {_tracker.LatestHands?.hands.Count ?? 0}");
            }

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("正面リセット (R)")) _driver?.RequestCalibration();
            if (GUILayout.Button("カメラ切替")) StartCamera(_cameraIndex + 1);
            GUILayout.EndHorizontal();
            if (_webcam != null) GUILayout.Label($"カメラ: {_webcam.deviceName} ({_webcam.width}x{_webcam.height})", Wrap());

            // Webカメラのプレビュー（鏡像で表示）
            if (_webcam != null && _webcam.width > 16)
            {
                float pw = w - 30, ph = pw * _webcam.height / _webcam.width;
                var r = GUILayoutUtility.GetRect(pw, ph);
                GUI.DrawTextureWithTexCoords(r, _webcam, new Rect(1, 0, -1, 1));
                DrawLandmarks(r);
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>トラッキング</b>", Rich());
            if (_driver != null)
            {
                _driver.EnableBody = GUILayout.Toggle(_driver.EnableBody, " 体・腕");
                _driver.EnableHands = GUILayout.Toggle(_driver.EnableHands, " 手・指");
                _driver.EnableHappy = GUILayout.Toggle(_driver.EnableHappy, " 笑顔で「喜」表情");
                _driver.SwapBlinkLeftRight = GUILayout.Toggle(_driver.SwapBlinkLeftRight, " ウインクの左右を入れ替える");
                if (_tracker != null)
                {
                    _tracker.EnableBody = _driver.EnableBody;
                    _tracker.EnableHands = _driver.EnableHands;
                }
                _driver.BoneSmoothing = Slider("動きの追従", _driver.BoneSmoothing, 0.05f, 1f);
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>Looking Glass 表示</b>", Rich());
            float h = Slider("注視点の高さ", focusHeight, 0.3f, 2.0f);
            float s = Slider("表示範囲（小さいほど寄り）", viewSize, 0.1f, 1.5f);
            float d = Slider("注視点の前後", focusDepth, -0.5f, 0.5f);
            if (h != focusHeight || s != viewSize || d != focusDepth)
            {
                focusHeight = h; viewSize = s; focusDepth = d;
                ApplyContainer();
            }

            GUILayout.Space(6);
            GUILayout.Label("<b>モデル（.vrm のパス）</b>", Rich());
            _modelPathInput = GUILayout.TextField(_modelPathInput);
            if (GUILayout.Button("読み込む")) LoadAvatar(ResolveModelPath(_modelPathInput.Trim().Trim('"')));

            GUILayout.Space(6);
            GUILayout.Label("<b>診断（LKG の視点数の確認用）</b>", Rich());
            if (GUILayout.Button("比較用の立方体と球を表示")) SpawnDiagnostics();
            if (GUILayout.Button("アバターの材質を URP Lit に置き換え")) ReplaceAvatarMaterialsWithLit();

            GUILayout.Space(6);
            GUILayout.Label("H: パネルの表示切替 / R: 正面リセット", Wrap());
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        // ---- 診断用 ----
        // 赤い立方体 = URP Lit（静止メッシュ）、球 = アバターと同じ MToon 材質（静止メッシュ）
        void SpawnDiagnostics()
        {
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Diag Cube (URP Lit)";
            Destroy(cube.GetComponent<Collider>());
            cube.transform.SetPositionAndRotation(new Vector3(-0.4f, focusHeight, 0), Quaternion.Euler(20, 30, 0));
            cube.transform.localScale = Vector3.one * 0.15f;
            if (lit != null) cube.GetComponent<Renderer>().material = new Material(lit) { color = Color.red };

            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.name = "Diag Sphere (MToon)";
            Destroy(sphere.GetComponent<Collider>());
            sphere.transform.position = new Vector3(0.4f, focusHeight, 0);
            sphere.transform.localScale = Vector3.one * 0.2f;
            var mtoon = _vrm != null ? _vrm.GetComponentInChildren<Renderer>()?.sharedMaterial : null;
            if (mtoon != null) sphere.GetComponent<Renderer>().sharedMaterial = mtoon;
            _status = $"診断: 立方体(URP Lit) と 球({(mtoon != null ? mtoon.shader.name : "材質なし")}) を表示しました";
        }

        void ReplaceAvatarMaterialsWithLit()
        {
            if (_vrm == null) return;
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit == null) { _status = "URP Lit シェーダーが見つかりません"; return; }
            int count = 0;
            foreach (var r in _vrm.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null) continue;
                    var m = new Material(lit);
                    if (mats[i].HasProperty("_MainTex")) m.SetTexture("_BaseMap", mats[i].GetTexture("_MainTex"));
                    if (mats[i].HasProperty("_Color")) m.SetColor("_BaseColor", mats[i].GetColor("_Color"));
                    m.SetFloat("_AlphaClip", 1);
                    m.EnableKeyword("_ALPHATEST_ON");
                    mats[i] = m;
                    count++;
                }
                r.sharedMaterials = mats;
            }
            _status = $"診断: {count} 個の材質を URP Lit に置き換えました";
        }

        void DrawLandmarks(Rect r)
        {
            // 鏡像のプレビューに合わせて x を反転して描く
            void Dot(Vector3 p, Color c, float size)
            {
                float x = r.x + (1 - p.x) * r.width, y = r.y + p.y * r.height;
                var old = GUI.color;
                GUI.color = c;
                GUI.DrawTexture(new Rect(x - size / 2, y - size / 2, size, size), Texture2D.whiteTexture);
                GUI.color = old;
            }
            var face = _tracker?.LatestFace;
            if (face != null) for (int i = 0; i < face.landmarks.Length; i += 8) Dot(face.landmarks[i], new Color(0.5f, 0.85f, 1f), 2);
            var pose = _tracker?.LatestPose;
            if (pose != null) for (int i = 11; i <= 16; i++) Dot(pose.image[i], new Color(1f, 0.8f, 0.4f), 6);
            var hands = _tracker?.LatestHands;
            if (hands != null) foreach (var hd in hands.hands) foreach (var p in hd.image) Dot(p, new Color(0.6f, 1f, 0.55f), 3);
        }

        static string Mark(bool b) => b ? "○" : "×";
        static GUIStyle Rich() => new GUIStyle(GUI.skin.label) { richText = true };
        static GUIStyle Wrap() => new GUIStyle(GUI.skin.label) { wordWrap = true };

        static float Slider(string label, float value, float min, float max)
        {
            GUILayout.Label($"{label}: {value:0.00}");
            return GUILayout.HorizontalSlider(value, min, max);
        }
    }
}
