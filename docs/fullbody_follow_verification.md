# FullBodyFollow 実装・検証記録

実施日：2026-10-28（JST）
対象：Unity 6000.3.24f1 / Windows x64 / `FullBodyFollow`

## 結果

ソフトウェアの実装、自動テスト、モックでの記録・追従、Windowsビルドを完了した。
**実機検証はユーザーの指示により後日実施する。実機で使用できることや測定精度は、現時点では確認済みとしない。**

| 確認 | 結果 | 証跡（ローカル、Git管理外） |
|---|---|---|
| EditMode | 33件すべて成功 | `FullBodyFollow/Logs/editmode-verified.xml` |
| シーン生成・参照検査 | 実機／モックの両シーン成功 | `FullBodyFollow/Logs/smoke-verified.log` |
| 1分の統合確認 | 合成入力→位置合わせ→記録→保存・読込→追従→ログが成功 | `FullBodyFollow/Logs/quick-check-result.json` |
| 床・球・辺 | GPU描画画像を確認、シェーダーエラーなし | `FullBodyFollow/Logs/mock-mirror.png` |
| 実行時例外 | 最終の統合確認でなし | `FullBodyFollow/Logs/smoke-verified.log` |
| Windows x64 | ビルド成功 | `FullBodyFollow/Logs/build-verified.log` |
| REBOCAP DLL | x64 DLLをプレイヤーに配置。接続を開かず、DLL読み込み・インスタンス生成・解放が成功 | `Builds/Windows/FullBodyFollow_Data/Plugins/x86_64/rebocap_ws_sdk.dll` |
| ログの照合 | 最終モック試行：生672フレーム、描画19,578フレーム、事象9件。照合成功 | `FullBodyFollow/Logs/log-audit.json` |

描画フレーム数・頻度はバッチモードの実行結果であり、Quest Link の実効更新頻度ではない。実機の頻度は別途確認する。

## テストと仕様の対応

| 対象 | 検証内容 |
|---|---|
| 順運動学 | SMPL親配列、単位回転、既知回転、Local/Global、XYZW/WXYZ、ゼロ四元数の扱い |
| 5頂点 | Hand/Wrist、Ankle/Foot、Headローカル／重力方向オフセット |
| 位置合わせ | yawと水平移動、鉛直位置維持、±180度をまたぐ平均、3秒未満の拒否 |
| 骨格 | 未実測値を比で補完しない、24 offsetからの登録用骨格、12接地点の順序と高さ |
| 表示 | 2側×15要素、球と辺の独立性、側全体、連動、4プリセット |
| 保存・読込 | 生96成分、骨盤、受信時刻、SDK時刻、接地点、スレッド番号の往復一致 |
| 再生 | SDK時刻に基づく線形補間、開始前の静止区間、配置変換、重複時刻の拒否 |
| 入力源 | キュー全件の取り出し、ファイル入力での時刻基準の再送 |
| 事象・無効化 | 色と表示状態変更、切断、不連続、停止時のキュー保存、前セッションのマーカーを混ぜない |
| 描画ログ | 画面へ適用した時点の座標・表示状態を固定して保存し、その後の設定変更で上書きしない |

別途 `Tools/audit_smoke_logs.py` で、すべての描画ログの受信フレーム番号が生ログに存在すること、自分側座標の一致、相手側の時刻補間・配置の一致、頭部差の一致、表示状態番号の存在、開始姿勢中の相手非表示を確認した。

## 実装の入口

| 機能 | ファイル |
|---|---|
| 骨格・設定・メタデータ | `FullBodyFollow/Assets/FullBodyFollow/Runtime/Models.cs`、`SessionFiles.cs` |
| 順運動学・位置合わせ | `Runtime/PoseMath.cs` |
| 実機・合成・ファイル入力 | `Runtime/PoseSources.cs` |
| 記録・追従・事象 | `Runtime/SessionEngine.cs` |
| 描画・HMD・操作画面 | `Runtime/ExperimentApp.cs`、`BodyView.cs`、`HeadView.cs`、`OperatorPanel.cs` |
| シーン・ビルド・統合確認 | `Editor/SceneBuilder.cs`、`Runtime/QuickCheck.cs` |
| 自動テスト | `Tests/EditMode/` |

`Runtime/` 等の略記は `FullBodyFollow/Assets/FullBodyFollow/` からの相対パス。
操作手順とログの解釈は [`../FullBodyFollow/README.md`](../FullBodyFollow/README.md) を参照する。

## 実機確認（後日）

以下はすべて **未確認**。実施後に日時・機材／クライアント版・設定・対応ログフォルダ・観察結果を追記する。

| # | 確認対象 | 結果 |
|---|---|---|
| 1 | 四元数の成分順、Local/Global、関節の親 | 未確認 |
| 2 | 骨盤原点、床、UnityCoordinate の前／右／上 | 未確認 |
| 3 | 骨格登録の効果と axes | 未確認 |
| 4 | 実機コールバックスレッド、60 fps、SDK時刻分解能 | 未確認 |
| 5 | 既知位置に置いた5頂点の精度 | 未確認 |
| 6 | 10分程度の頭部差・ドリフト | 未確認 |
| 7 | 頭センサとHMDの干渉、6軸・抗磁設定 | 未確認 |
| 8 | AI接地／地面IKと動き出しの関係 | 未確認 |
| 9 | PCモードのバッファ設定 | 未確認 |
| 10 | Quest Linkの実効更新頻度 | 未確認 |

開始時には原点の自動リセット・胸のダブルタップリセットが OFF であることも確認する。
HMD内に実験者UIが表示されないこと、Floor原点、近接クリップ面、色とグリッドの見え方、HMD無しの演者の手入力による部屋合わせも実機で確認する。

未確認状態では `Check` の診断取得を使う。実機用の通常記録・追従は、実測骨格と確認済みの解釈・骨格登録・クライアント設定・位置合わせを必要とする。

## 今回合意した仕様補足

- HMDなしの演者は、部屋への水平 X/Z と yaw を実験者が入力し、方式と変換を保存する。
- 未承認の体格比は補完に使わない。実測寸法または24 offsetを必須とし、合成骨格はモック専用とする。
- 実機確認は後日とし、自動テストの成功を実機検証済みの印に置き換えない。
