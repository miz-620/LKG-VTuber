# LKG VTuber — A案（Unity 6 版）

Webカメラで顔・体・手を推定し、VRM モデルを動かして Looking Glass に表示する Unity 版です。
操作パネルはメインモニター、ホログラムは LKG に出ます。

```
Webカメラ → MediaPipe（顔 / 体 / 手、CPU・別スレッド） → VRM の ControlRig・表情・視線 → LKG Unity Plugin 4.0 → LKG
```

## 構成

| 項目 | 内容 |
|---|---|
| Unity | 6000.1.5f1（URP） |
| Looking Glass | Unity Plugin 4.0.1-alpha（Unity 6.1 用。URP 17.1.0 同梱版を公式配布元から導入） |
| VRM | UniVRM v0.131.5（`com.vrmc.gltf` / `com.vrmc.vrm`。`Packages/` の .tgz） |
| トラッキング | MediaPipeUnityPlugin v0.16.3（`Packages/` の .tgz） |
| モデル | 各自で `Assets/StreamingAssets/models/AvatarSample_A.vrm` に配置 |
| 推定モデル | `Assets/StreamingAssets/mediapipe/*.task` |

## 初回セットアップ

1. Git LFS をインストールし、クローンしたリポジトリで `git lfs pull` を実行します。
2. [Looking Glass の公式手順](https://lfdocs.lookingglassfactory.com/software/index/unity-plugin-4.0-alpha)から Unity 6.1 用の 4.0.1-alpha をダウンロードします。
3. ZIP に入っている `com.unity.render-pipelines.core`、`com.unity.render-pipelines.universal`、`jp.keijiro.klak.syphon`、`jp.keijiro.klak.spout` を `LKG-VTuber-Unity/Packages/` にコピーします。
4. [VRoid Hub](https://hub.vroid.com/characters/2843975675147313744/models/5644550979324015604) から AvatarSample_A を入手し、`LKG-VTuber-Unity/Assets/StreamingAssets/models/AvatarSample_A.vrm` に置きます。
5. Unity Hub から `LKG-VTuber-Unity` を開きます。初回はパッケージの取り込みに時間がかかります。
6. **Assets → Import Package → Custom Package** から `Looking Glass Unity Plugin 4.0.1-alpha.unitypackage` をインポートします。
7. メニュー **LKG VTuber → 1. プロジェクトを設定する** を実行します。
8. メニュー **LKG VTuber → 2. VTuber シーンを作成する** を実行し、`Assets/LKGVTuber/Scenes/LKG VTuber.unity` を開いて再生します。

## エディタでの確認方法

- Game ビューの Display 1 に操作パネルが出ます。
- LKG への表示は、Looking Glass Bridge を起動したうえで、デスクトップの `lkg-preview-win` を起動すると Live Preview で確認できます。
- ビルドした場合は、LKG が 2 枚目のディスプレイとして自動で使われます。

## 操作

- **R**：正面リセット（今の顔の向きを「正面」にする）
- **H**：操作パネルの表示切替
- パネルで、体・手・表情のオン/オフ、追従の速さ、LKG の注視点の高さ・表示範囲・前後、モデルの差し替えができます。

## ファイル

```
Assets/LKGVTuber/Scripts/VTuberApp.cs         全体（VRM 読み込み・Webカメラ・操作パネル・LKG 表示範囲）
Assets/LKGVTuber/Scripts/MediaPipeTracker.cs  MediaPipe（顔 / 体 / 手を 3 スレッドで並列推定）
Assets/LKGVTuber/Scripts/VrmAvatarDriver.cs   推定結果 → VRM のボーン・表情・視線
Assets/LKGVTuber/Scripts/TrackingData.cs      推定結果のデータ型
Assets/LKGVTuber/Shaders/MToon10_LKG.shader   LKG の多視点描画に対応させた MToon（読み込み時に自動で差し替え）
Assets/LKGVTuber/Editor/LKGVTuberSetup.cs     メニュー「LKG VTuber」（プロジェクト設定・シーン作成）
```

## MToon の LKG 対応について

LKG Unity Plugin 4.0 は、全シェーダーに多視点モードのキーワード（`UNITY_STEREO_INSTANCING_ENABLED`）を立てて、
1 回の描画で全視点を描きます。このキーワードの受け口は、プラグインが URP の `DOTS.hlsl` 経由で URP 標準シェーダーにだけ足しています。
UniVRM の MToon はそれを読み込まないため 1 視点にしか描かれません。
そこで `MToon10_LKG.shader` で受け口（と `GEN_VIEWS_ON`）を追加し、VRM 読み込み時に MToon の材質をこのシェーダーへ差し替えています。
ほかの自作・外部シェーダーを使う場合も、同じ 2 行の `#pragma multi_compile` が必要です。

## 既知の制限

- Windows の MediaPipe は GPU 推論に非対応のため CPU で動きます（3 タスクを別スレッドで並列実行）。
- 体の向きは ±35°、首は 60°、手首は前腕に対して 80° までに制限しています。
- 足は動かしません（上半身のみ）。

同梱の UniGLTF パッケージから Duck のサンプル画像を除いています。

## 同梱素材のライセンス

- [Unity URP テンプレートの著作権と Unity Companion License](../licenses/Unity-URP-Template-LICENSE.txt)
- [UniVRM と MToon](../licenses/UniVRM-LICENSE.txt)
- [MediaPipeUnityPlugin の MIT ライセンス](../licenses/MediaPipeUnityPlugin-LICENSE.txt)と[同梱ライブラリのライセンス表示](../licenses/MediaPipeUnityPlugin-Third-Party-Notices.md)
- [MediaPipe](../licenses/Apache-2.0.txt)
- [AvatarSample_A の利用条件](https://hub.vroid.com/characters/2843975675147313744/models/5644550979324015604)
