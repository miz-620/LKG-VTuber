using System.Collections.Generic;
using UnityEngine;

namespace LKGVTuber
{
    // MediaPipe の推定結果を、スレッド間で受け渡しやすいプレーンな形にしたもの。
    // 座標は MediaPipe のまま（x: 画像の右, y: 画像の下, z: カメラから遠ざかる向き）。

    public sealed class FaceResult
    {
        public long timestamp;
        public Vector3[] landmarks;                 // 正規化座標 (0..1)。478 点
        public Dictionary<string, float> blendshapes;
    }

    public sealed class PoseResult
    {
        public long timestamp;
        public Vector3[] world;                     // メートル単位、腰の中心が原点。33 点
        public Vector3[] image;                     // 正規化座標。33 点
        public float[] visibility;
    }

    public sealed class HandData
    {
        public Vector3[] world;                     // メートル単位。21 点
        public Vector3[] image;                     // 正規化座標。21 点
        public string handedness;
    }

    public sealed class HandsResult
    {
        public long timestamp;
        public List<HandData> hands = new List<HandData>();
    }
}
