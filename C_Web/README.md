# LKG VTuber — C案（Web版プロトタイプ）

Webカメラで顔・体・手を推定し、VRM モデルを動かして Looking Glass に表示する、ブラウザ版の検証用プロトタイプです。
「Webカメラでどこまで取れるか」「LKG でどう見えるか」を確かめるための捨て前提の実装です。

```
Webカメラ → MediaPipe（顔 / 体 / 手） → Kalidokit（ボーン回転） → three-vrm（VRM） → Looking Glass WebXR → LKG
```

## 必要なもの

- Node.js（LTS 版）: https://nodejs.org/
- Chrome または Edge（Chromium 系推奨。Safari は非対応）
- Looking Glass Bridge（起動しておく）: https://lookingglassfactory.com/software/looking-glass-bridge
- Webカメラ

## 1. モデルを置く（初回のみ）

VRoid Hub から「AvatarSample_A」をダウンロードし、次の名前で置いてください。

```
C_Web/public/models/AvatarSample_A.vrm
```

- モデルページ: https://hub.vroid.com/characters/2843975675147313744/models/5644550979324015604
- ダウンロードには pixiv アカウントでのログインが必要です。
- 置かなくても、起動後に任意の .vrm を画面へドラッグ＆ドロップすれば読み込めます。

## 2. 起動

`start.bat` をダブルクリック（初回は依存パッケージのインストールに数分かかります）。
ブラウザで http://localhost:5173/ が開きます。

コマンドで起動する場合:

```
npm install
npm run dev
```

## 3. 使い方

1. 「① カメラ開始」→ カメラの使用を許可（モデルの読み込みに数秒かかります）
2. 左上に「LKG 検出: …」と出ていることを確認（「未検出」なら Looking Glass Bridge を起動してページを再読み込み）
3. 「ENTER LOOKING GLASS」を押す
   - 初回は Chrome が「ウィンドウの管理と配置」の許可を求めてくるので「許可」→ LKG の画面上に直接ウィンドウが開く
   - 許可しなかった場合や LKG の画面が見つからない場合は小さなウィンドウが開くので、LKG へドラッグしてダブルクリック（全画面）
   - 何も開かないときは、アドレスバー右端の「ポップアップがブロックされました」アイコンから localhost のポップアップを許可して、もう一度押す
4. 左パネルのスライダーで、注視点の高さ・表示範囲・立体感を調整する

表示はミラー（演者が右手を上げると、向かい合ったアバターは左手を上げる＝鏡と同じ見え方）です。

## 調整ポイント

| やりたいこと | 場所 |
|---|---|
| 動きをもっと滑らかに / 機敏に | `src/config.js` の `smoothing` |
| まばたき・口の効き具合 | `src/rig.js` の `applyBlendshapes()` の `remap()` の値 |
| ボーンへの割り当て・左右の対応 | `src/rig.js` の `applyTracking()` |
| 推定の設定（GPU/CPU、カメラ解像度） | `src/config.js` / `src/tracker.js` |

重いときは、左パネルの「軽量モード」をオンにするか、「手・指」をオフにしてください。

## ファイル構成

```
index.html                画面（左パネル + 3D 表示）
src/main.js               全体のつなぎ込み、UI
src/scene.js              three.js、VRM の読み込み、Looking Glass への出力
src/tracker.js            MediaPipe（顔 / 体 / 手）
src/rig.js                推定結果 → VRM ボーン回転・表情
src/config.js             調整用の値
public/mediapipe/*.task   MediaPipe のモデル（同梱）
public/mediapipe/wasm/    npm install 時に自動でコピーされる
public/models/            VRM を置く場所
```

## 既知の制限（プロトタイプなので割り切っている点）

- 推定（3 モデル）と描画が同じメインスレッドで動くため、PC によっては fps が落ちます。
- Kalidokit はメンテナンスが止まっているライブラリです。腕を体の前に出すポーズなど、奥行きの推定が難しい動きは破綻しやすいです。
- 体の向き（腰・背骨の左右回転）は誤検出しやすいため、正面付近 ±40° に制限しています。
- 足は動かしません（上半身のみ）。
- 視線（目の向き）の左右が逆に感じる場合は、`src/rig.js` の `gazeTarget.yaw` の符号を反転してください。
