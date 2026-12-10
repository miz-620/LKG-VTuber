using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Mediapipe;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using UnityEngine;
using Debug = UnityEngine.Debug;
using MpImage = Mediapipe.Image;
using MpLandmark = Mediapipe.Tasks.Components.Containers.Landmark;
using MpNormalizedLandmark = Mediapipe.Tasks.Components.Containers.NormalizedLandmark;
using RunningMode = Mediapipe.Tasks.Vision.Core.RunningMode;
using TaskBaseOptions = Mediapipe.Tasks.Core.BaseOptions;

namespace LKGVTuber
{
    /// <summary>
    /// Webカメラの最新フレームを、顔 / 体 / 手 の 3 つの MediaPipe タスクで推定する。
    /// 3 タスクはそれぞれ別スレッドで並列に動き、メインスレッド（描画）を止めない。
    /// Windows の MediaPipe は GPU 推論に対応していないので CPU で動かす。
    /// </summary>
    public sealed class MediaPipeTracker : IDisposable
    {
        // ---- 最新の推定結果（メインスレッドから読む） ----
        public FaceResult LatestFace => Volatile.Read(ref _face);
        public PoseResult LatestPose => Volatile.Read(ref _pose);
        public HandsResult LatestHands => Volatile.Read(ref _hands);
        public float FaceFps => _faceWorker?.Fps ?? 0;
        public float PoseFps => _poseWorker?.Fps ?? 0;
        public float HandFps => _handWorker?.Fps ?? 0;

        public bool EnableBody { get => _poseWorker.Enabled; set => _poseWorker.Enabled = value; }
        public bool EnableHands { get => _handWorker.Enabled; set => _handWorker.Enabled = value; }

        FaceResult _face;
        PoseResult _pose;
        HandsResult _hands;

        readonly SharedFrame _frame = new SharedFrame();
        Worker _faceWorker, _poseWorker, _handWorker;
        FaceLandmarker _faceLandmarker;
        PoseLandmarker _poseLandmarker;
        HandLandmarker _handLandmarker;
        FaceLandmarkerResult _faceResult;
        PoseLandmarkerResult _poseResult;
        HandLandmarkerResult _handResult;

        public void Initialize(string modelDirectory)
        {
            byte[] Load(string file) => File.ReadAllBytes(Path.Combine(modelDirectory, file));

            _faceLandmarker = FaceLandmarker.CreateFromOptions(new FaceLandmarkerOptions(
                new TaskBaseOptions(TaskBaseOptions.Delegate.CPU, modelAssetBuffer: Load("face_landmarker.task")),
                runningMode: RunningMode.VIDEO,
                numFaces: 1,
                outputFaceBlendshapes: true));
            _faceResult = FaceLandmarkerResult.Alloc(1, outputFaceBlendshapes: true);

            _poseLandmarker = PoseLandmarker.CreateFromOptions(new PoseLandmarkerOptions(
                new TaskBaseOptions(TaskBaseOptions.Delegate.CPU, modelAssetBuffer: Load("pose_landmarker_full.task")),
                runningMode: RunningMode.VIDEO,
                numPoses: 1));
            _poseResult = PoseLandmarkerResult.Alloc(1);

            _handLandmarker = HandLandmarker.CreateFromOptions(new HandLandmarkerOptions(
                new TaskBaseOptions(TaskBaseOptions.Delegate.CPU, modelAssetBuffer: Load("hand_landmarker.task")),
                runningMode: RunningMode.VIDEO,
                numHands: 2));
            _handResult = HandLandmarkerResult.Alloc(2);

            _faceWorker = new Worker("MP-Face", _frame, DetectFace);
            _poseWorker = new Worker("MP-Pose", _frame, DetectPose);
            _handWorker = new Worker("MP-Hand", _frame, DetectHands);
        }

        /// <summary>メインスレッドから、上下を MediaPipe 向き（上が先頭行）にそろえた RGBA を渡す。</summary>
        public void PushFrame(Color32[] pixelsBottomUp, int width, int height)
        {
            _frame.Write(pixelsBottomUp, width, height);
            _faceWorker.Signal();
            _poseWorker.Signal();
            _handWorker.Signal();
        }

        // ---------------- 推定（ワーカースレッド） ----------------

        void DetectFace(MpImage image, long ts)
        {
            if (_faceLandmarker.TryDetectForVideo(image, ts, null, ref _faceResult)
                && _faceResult.faceLandmarks != null && _faceResult.faceLandmarks.Count > 0)
            {
                var r = new FaceResult
                {
                    timestamp = ts,
                    landmarks = ToVectors(_faceResult.faceLandmarks[0].landmarks),
                    blendshapes = new Dictionary<string, float>(64),
                };
                if (_faceResult.faceBlendshapes != null && _faceResult.faceBlendshapes.Count > 0)
                {
                    foreach (var c in _faceResult.faceBlendshapes[0].categories)
                    {
                        if (!string.IsNullOrEmpty(c.categoryName)) r.blendshapes[c.categoryName] = c.score;
                    }
                }
                Volatile.Write(ref _face, r);
            }
            else
            {
                Volatile.Write(ref _face, null);
            }
        }

        void DetectPose(MpImage image, long ts)
        {
            if (_poseLandmarker.TryDetectForVideo(image, ts, null, ref _poseResult)
                && _poseResult.poseLandmarks != null && _poseResult.poseLandmarks.Count > 0
                && _poseResult.poseWorldLandmarks != null && _poseResult.poseWorldLandmarks.Count > 0)
            {
                var img = _poseResult.poseLandmarks[0].landmarks;
                var vis = new float[img.Count];
                for (int i = 0; i < img.Count; i++) vis[i] = img[i].visibility ?? 1f;
                Volatile.Write(ref _pose, new PoseResult
                {
                    timestamp = ts,
                    image = ToVectors(img),
                    world = ToVectors(_poseResult.poseWorldLandmarks[0].landmarks),
                    visibility = vis,
                });
            }
            else
            {
                Volatile.Write(ref _pose, null);
            }
        }

        void DetectHands(MpImage image, long ts)
        {
            var r = new HandsResult { timestamp = ts };
            if (_handLandmarker.TryDetectForVideo(image, ts, null, ref _handResult) && _handResult.handLandmarks != null)
            {
                for (int i = 0; i < _handResult.handLandmarks.Count; i++)
                {
                    if (_handResult.handWorldLandmarks == null || i >= _handResult.handWorldLandmarks.Count) break;
                    string label = null;
                    if (_handResult.handedness != null && i < _handResult.handedness.Count
                        && _handResult.handedness[i].categories != null && _handResult.handedness[i].categories.Count > 0)
                    {
                        label = _handResult.handedness[i].categories[0].categoryName;
                    }
                    r.hands.Add(new HandData
                    {
                        image = ToVectors(_handResult.handLandmarks[i].landmarks),
                        world = ToVectors(_handResult.handWorldLandmarks[i].landmarks),
                        handedness = label,
                    });
                }
            }
            Volatile.Write(ref _hands, r);
        }

        static Vector3[] ToVectors(List<MpNormalizedLandmark> list)
        {
            var a = new Vector3[list.Count];
            for (int i = 0; i < a.Length; i++) a[i] = new Vector3(list[i].x, list[i].y, list[i].z);
            return a;
        }

        static Vector3[] ToVectors(List<MpLandmark> list)
        {
            var a = new Vector3[list.Count];
            for (int i = 0; i < a.Length; i++) a[i] = new Vector3(list[i].x, list[i].y, list[i].z);
            return a;
        }

        public void Dispose()
        {
            _faceWorker?.Dispose();
            _poseWorker?.Dispose();
            _handWorker?.Dispose();
            _faceLandmarker?.Close();
            _poseLandmarker?.Close();
            _handLandmarker?.Close();
            _faceWorker = _poseWorker = _handWorker = null;
            _faceLandmarker = null;
            _poseLandmarker = null;
            _handLandmarker = null;
        }

        // ---------------- 内部クラス ----------------

        /// <summary>メインスレッドが書き、ワーカーが読む最新フレーム。</summary>
        sealed class SharedFrame
        {
            readonly object _lock = new object();
            readonly Stopwatch _clock = Stopwatch.StartNew();
            byte[] _rgba = Array.Empty<byte>();
            int _width, _height;
            long _id, _timestampMs;

            public void Write(Color32[] bottomUp, int width, int height)
            {
                lock (_lock)
                {
                    int size = width * height * 4;
                    if (_rgba.Length != size) _rgba = new byte[size];
                    // Unity のテクスチャは下の行が先頭なので、上下を反転して詰める
                    int row = width * 4;
                    for (int y = 0; y < height; y++)
                    {
                        int src = (height - 1 - y) * width;
                        int dst = y * row;
                        for (int x = 0; x < width; x++)
                        {
                            var c = bottomUp[src + x];
                            int o = dst + x * 4;
                            _rgba[o] = c.r;
                            _rgba[o + 1] = c.g;
                            _rgba[o + 2] = c.b;
                            _rgba[o + 3] = 255;
                        }
                    }
                    _width = width;
                    _height = height;
                    _id++;
                    _timestampMs = _clock.ElapsedMilliseconds;
                }
            }

            /// <summary>新しいフレームがあれば dest にコピーして true。</summary>
            public bool TryCopy(ref long lastId, ref byte[] dest, out int width, out int height, out long timestampMs)
            {
                lock (_lock)
                {
                    width = _width;
                    height = _height;
                    timestampMs = _timestampMs;
                    if (_id == lastId || _width == 0) return false;
                    if (dest == null || dest.Length != _rgba.Length) dest = new byte[_rgba.Length];
                    Buffer.BlockCopy(_rgba, 0, dest, 0, _rgba.Length);
                    lastId = _id;
                    return true;
                }
            }
        }

        /// <summary>1 つのタスクを専用スレッドで回す。</summary>
        sealed class Worker : IDisposable
        {
            public volatile bool Enabled = true;
            public float Fps { get; private set; }

            readonly SharedFrame _frame;
            readonly Action<MpImage, long> _detect;
            readonly Thread _thread;
            readonly AutoResetEvent _signal = new AutoResetEvent(false);
            volatile bool _running = true;
            byte[] _buffer;
            long _lastId = -1;
            long _lastTs = -1;
            int _count;
            readonly Stopwatch _fpsClock = Stopwatch.StartNew();

            // MediaPipe の Image はこちらのバッファを参照するだけなので、解放処理は何もしない
            static readonly ImageFrame.Deleter NoopDeleter = OnDelete;
            [AOT.MonoPInvokeCallback(typeof(ImageFrame.Deleter))]
            static void OnDelete(IntPtr _) { }

            public Worker(string name, SharedFrame frame, Action<MpImage, long> detect)
            {
                _frame = frame;
                _detect = detect;
                _thread = new Thread(Loop) { Name = name, IsBackground = true };
                _thread.Start();
            }

            public void Signal() => _signal.Set();

            void Loop()
            {
                while (_running)
                {
                    _signal.WaitOne(500);
                    if (!_running) break;
                    if (!Enabled) continue;
                    if (!_frame.TryCopy(ref _lastId, ref _buffer, out int w, out int h, out long ts)) continue;

                    // VIDEO モードはタイムスタンプが単調増加である必要がある
                    if (ts <= _lastTs) ts = _lastTs + 1;
                    _lastTs = ts;

                    var handle = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
                    try
                    {
                        // Image はパケット作成時に MediaPipe 側へ移譲・破棄される
                        var image = new MpImage(ImageFormat.Types.Format.Srgba, w, h, w * 4, handle.AddrOfPinnedObject(), NoopDeleter);
                        _detect(image, ts);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        Thread.Sleep(200);
                    }
                    finally
                    {
                        handle.Free();
                    }

                    _count++;
                    var elapsed = _fpsClock.ElapsedMilliseconds;
                    if (elapsed >= 1000)
                    {
                        Fps = _count * 1000f / elapsed;
                        _count = 0;
                        _fpsClock.Restart();
                    }
                }
            }

            public void Dispose()
            {
                _running = false;
                _signal.Set();
                if (_thread.IsAlive) _thread.Join(2000);
                _signal.Dispose();
            }
        }
    }
}
