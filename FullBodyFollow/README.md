# FullBodyFollow

`../docs/fullbody_follow_spec.md`（版 1.1）に基づく、新規の PC VR プロジェクトです。
現在の範囲は **プロジェクト作成・基本設定まで** です。旧 `My project` のアセットや実装は使用していません。

## 開き方

Unity Hub の「Add / ディスクから追加」で、この `FullBodyFollow` フォルダを選び、Unity **6000.3.24f1** で開いてください。

## 基本設定

- 対象：Windows Standalone x64
- Graphics API：Direct3D 11
- XR Plug-in Management 4.6.1：Standalone の OpenXR を有効化、起動時に XR を初期化
- OpenXR Plugin 1.18.0
- Input System 1.20.0：Active Input Handling は Input System Package (New)
- Test Framework 1.6.0：今後の EditMode テスト用（テスト自体は未実装）
- Run In Background：有効
- 空の Unity プロジェクトから作成した Built-in Render Pipeline の初期状態
- Meta XR SDK、REBOCAP Unity SDK、旧プロジェクトへの参照は追加していません

Unity メニュー `Full Body Follow > Apply Basic Project Settings` で基本設定を再適用できます。
`Full Body Follow > Validate Basic Project Settings` で Windows x64、OpenXR、Input System の設定を検査できます。
パッケージの版は `Packages/manifest.json` と `Packages/packages-lock.json` に保存します。

## 次の実装で行うこと

実験シーン、XR カメラと Floor 原点、床、5頂点の描画、操作画面、記録・追従、モック入力、ログ、テストは未実装です。
シーンは仕様書 §11 に従い、生成・参照検査メニューを実装してから作成します。

REBOCAP C# SDK v2 の `RebocapWsSdk.cs` と x64 の `rebocap_ws_sdk.dll` も未導入です。
導入時は DLL のプラットフォームを Windows x86_64 に限定してください。
四元数の成分順・ローカル／グローバル・骨格登録時の axes は仕様書 §10 の実機確認で決定します。
未実測区間の体格比は、出典と値について確認を受けてから導入します。

PC VR の実機確認時は Meta Quest Link アプリでアクティブな OpenXR ランタイムを設定してください。
これは PC 側の設定であり、このプロジェクトからは変更していません。
HMD なしのモック実行への切り替えも、今後の実装範囲です。

`Library`、`Logs` などはリポジトリ共通の `.gitignore` で除外されます。
このフォルダ直下の `recordings` と `trials` も、メタデータを含めて Git 管理から除外します。
