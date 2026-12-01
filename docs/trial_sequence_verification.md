# 試行の系列と、移行の試行のログの解析 検証記録

実施日：2026-12-02（JST）
対象：Unity 6000.3.24f1 / Windows x64 / `FullBodyFollow`、アプリの版 1.4.0。解析は Python 3.12、numpy 2.5.4、matplotlib 3.11.2
仕様：[`trial_sequence_spec.md`](trial_sequence_spec.md)、[`posture_transition_spec.md`](posture_transition_spec.md)（2026-12-02 の改訂の部分）、解析の量の定義は [`../analysis/README_transitions.md`](../analysis/README_transitions.md)

## 結果

計画のファイルの読み取り、系列のファイルを作る道具、系列を使った実施、そのログを実装し、エディタ（合成の録画、モック）で確かめた。あわせて、移行の録画の確認に、演者の静止の二つの注意、両手の動きのなす角と距離の比、視野の見当の外にいた区間を足した。
**実機では確かめていない。** 下の「実機でしか確かめられないこと」に分けて書く。

検証は、プロジェクトの複製で行った（GUI の Unity が元のプロジェクトを開いていると、バッチモードがロックで失敗するため）。証跡のファイルは複製の中にあり、Git の管理の外にある。

## 確かめたこと

| 確認 | 結果 | 証跡（ローカル、Git 管理外） |
|---|---|---|
| EditMode | 122 件すべて成功（既存 85、姿勢の移行 25（うち今回の追加 4）、試行の系列 12） | 複製の `results.xml`（最終の実行） |
| わざと誤らせる確認（コード） | 17 個の誤りを 5 回に分けて入れ、どれもテストが失敗して検出した（下の表） | 複製の `test_sqmutA.log`〜`test_sqmutE.log` |
| 1 分の確認（バッチモード） | 成功（全体で約 100 秒）。移行の再生の後に、見本の計画 → 系列のファイル（2 回作って同じになること）→ 実施（自動で進む設定。休憩、最後の試行のやり直しを含む）→ 実施のログと各試行の `meta.json` の確認、を通した | 複製の `Logs/quick-check-result.json`、`smoke.log` |
| ログの照合（実施） | `Tools/audit_sequence_logs.py` が、1 分の確認の実施について成功（下） | 実行の出力 |
| わざと誤らせる確認（ログ） | 実施のログの写しを 8 通りに書き換え、どれも照合が失敗して検出した（下の表）。書き換えていない写しでは成功 | 実行の出力 |
| ログの照合（移行） | `Tools/audit_transition_logs.py` が、足した項目（両手の動きの角と比、視野の見当の外にいた区間、静止の注意）を含めて成功 | 実行の出力 |
| 既存のログの照合 | `audit_smoke_logs.py`・`audit_contact_logs.py` が成功 | 実行の出力 |
| 画面の見え方 | ウィンドウのあるエディタで開き、画面を撮って見た：系列を作る窓（結果、計画の誤りのエラー）、`Follow` タブの `Sequence`（開く前、待っている、試行中、自動で始めるまでの残り、休憩、止めた後、系列の終わり、閉じた後）、確認の窓（設定の欄、両手の動きの行、視野の見当の外にいた区間） | 複製の `Shots/` |
| Windows x64 のビルド | 成功（プレイヤーは起動していない） | 複製の `build.log` |

画面を撮った後に、系列を作る窓の文言を 2 か所直した（元の種の欄の名前を短くし、行の数の書き方を直した）。直した後の画面は撮っていない。

### テストと仕様の対応

| 仕様 | テスト |
|---|---|
| §3 計画の読み取り（設定、見出し、列の順、引用符、コメント、BOM、既定） | `SequenceTests.PlanReadsSettingsHeaderRowsQuotesAndComments` |
| §3 エラーと行の番号（33 通り） | `SequenceTests.PlanErrorsNameTheirLine` |
| §4.3 種（FNV-1a の公表の値、鍵の文字列） | `SequenceTests.SeedsComeFromFnv1aOfTheirKey` |
| §4.3 種の割り付け（`item`、`row`、計画に書いた種、参加者と元の種） | `SequenceTests.ItemSeedsFollowRecordingAndRangeAndRowSeedsFollowTheRow` |
| §4.4 表示の名前、未実装の名前 | `SequenceTests.DisplayNamesGiveTheirStates` |
| §4.1・§4.2 行の順、同じ入力から同じファイル、書いて読むと同じ値 | `SequenceTests.SequenceKeepsThePlanOrderAndIsTheSameForTheSameInputs` |
| §4.5 録画と範囲の検査、壊れた系列のファイルを拒む | `SequenceTests.BuildChecksRecordingsRangesAndNames` |
| §5.1・§5.2・§6 実施の進行とログ、§8 設定を戻す | `SequenceTests.SessionRunsTheRowsInOrderWithTheirDisplayAndSettingsAndLogsThem` |
| §5.2 止めた試行、やり直し、回、`superseded` | `SequenceTests.StoppedTrialStaysAtItsRowAndRedoCountsAttempts` |
| §5.2 飛ばす、移る、始められないとき。§4.5 区間のファイルが変わっていたとき | `SequenceTests.SkipJumpAndFailedStartsAreLoggedWithoutCountingAnAttempt` |
| §5.3 自動で進む | `SequenceTests.TrialsStartByThemselvesOnlyInsideABlockAfterACompletedValidTrial` |
| §4.5・§5.1 実施を始めるときの検査 | `SequenceTests.OpeningASessionChecksTheRecordingsAgainstTheCurrentSettings` |
| 移行の仕様 §4.4 演者の静止の注意 | `TransitionTests.StillnessOutsideTheTwoLimitsIsReportedExceptBeforeTheFirstTransition` |
| 移行の仕様 §5.2 両手の動きのなす角と距離の比 | `TransitionTests.BothHandsMovingReportTheAngleAndTheRatioOfTheirDisplacements` |
| 移行の仕様 §5.2 視野の見当の外にいた区間 | `TransitionTests.StaysOutsideTheViewAreFollowedAcrossHoldPoints` |
| 移行の仕様 §5.3 前の形のファイルを読める | `TransitionTests.FileSavedBeforeTheLaterFieldsStillLoads` |

実施のテストは、実際の進行のクラス（`SessionEngine`）に、テストがフレームと時刻を手で与えて、試行を最後まで再生させている。種は、別に計算した FNV-1a の公表の値（空の文字列、`a`、`foobar`）と照合している。SHA-256 は、`abc` の公表の値と照合している。

### わざと誤らせる確認（コード）

複製のコードだけを書き換えて、テストを実行した。元のコードは変えていない。1 回に複数の誤りを入れたので、表の「失敗したテスト」には、その誤りだけで失敗することが言えるテストを書いた（同じ回のほかの誤りの影響を受けないテスト。切り分けられなかった 3 つは、別の回で入れ直した）。

| 入れた誤り | 失敗したテスト |
|---|---|
| FNV-1a の乗数を変える | `SeedsComeFromFnv1aOfTheirKey` |
| `item` の設定でも、行ごとの種にする | `ItemSeedsFollowRecordingAndRange…` |
| 自分の側 1 点と 5 点を入れ替える | `DisplayNamesGiveTheirStates` |
| ブロックの逆戻りを通す | `PlanErrorsNameTheirLine` |
| 行を逆の順に並べる | `SequenceKeepsThePlanOrder…` ほか |
| 止めた試行の後も、次の行へ進む | `StoppedTrialStaysAtItsRow…` |
| ブロックの変わり目でも、自動で始める | `TrialsStartByThemselves…` |
| HMD の追跡が無くても試行を始める | `SkipJumpAndFailedStarts…` |
| 試行の `meta.json` に回を書かない | `SessionRunsTheRowsInOrder…` |
| 実施を始めるとき、区間のファイルと録画・頂点の定義の対応を確かめない | `OpeningASessionChecks…` |
| 計画の数の桁数の検査を外す | `PlanErrorsNameTheirLine` |
| 最初の移行にも「長すぎる」注意を出す | `StillnessOutsideTheTwoLimits…`、`SampleRecordingGivesItsFourTransitions…` |
| 距離の比を、短い方 ÷ 長い方にする | `BothHandsMovingReport…` |
| 出た所を、1 つ前のフレームの位置にする | `StaysOutsideTheView…` |
| 実施を閉じても、表示を戻さない | `SessionRunsTheRowsInOrder…` |
| `superseded` を常に 0 にする | `StoppedTrialStaysAtItsRow…` |
| 自動で始めるまでの秒数を待たない | `TrialsStartByThemselves…` |

### ログの照合（実施）

`Tools/audit_sequence_logs.py`（1 分の確認の実施）の出力：

- 系列：参加者 MOCK、元の種 20261202、5 行（試行 4、休憩 1）、進め方 auto、種の決め方 item
- 計画のファイルの SHA-256：`plan_lines` から作り直した値と一致
- 録画の区間のファイル：1 / 1 個を照合
- 表：5 行（行った試行 5、飛ばした行 0、やり直された回 1）、自動で始めた試行 2

照合は、`sequence.json` に入っている計画の行から、行と種を作り直して比べている。表示の状態は、表示の名前から作り直して、系列のファイルと、各試行の開始時の表示の両方と比べている。

### わざと誤らせる確認（ログ）

実施のフォルダ・試行のフォルダ・区間のファイルを別の場所に写し、写しを書き換えて照合した。

| 書き換え | 照合の結果 |
|---|---|
| （書き換えない） | 成功 |
| 表の `superseded` を 0 にする | 失敗（表の `superseded`） |
| 試行の `meta.json` の表示の名前を変える | 失敗（系列の項目） |
| 試行の `meta.json` の条件の名前を変える | 失敗（系列の項目） |
| 系列のファイルの種を変え、実施の記録の SHA-256 も合わせて書き換える | 失敗（計画から作り直した種と違う） |
| 系列のファイルの種だけを変える | 失敗（実施を始めたときのファイルと違う） |
| 録画の区間のファイルを変える | 失敗（系列を作った後に変わっている） |
| 試行の開始時の表示で、辺を 1 本 ON にする | 失敗（開始時の表示が行の表示と違う） |
| 実験者が始めた試行を、自動で始めたことにする | 失敗（その行の `auto_wait` が無い） |

### 見本の録画の変更

見本の録画（[`posture_transition_spec.md`](posture_transition_spec.md) §9.2）の、動きと動きのあいだを 0.8 秒に詰めた（前は 1.3〜1.5 秒）。前のままだと、新しい「長すぎる」注意（1.2 秒超）が見本に出るため。動きの中身（部位、向き、長さ）は変えていない。検出された動き出しは、作った動かし始めの 0.07〜0.13 秒後で、前と同じ（テストの出力）。[`posture_transition_verification.md`](posture_transition_verification.md) の表の時刻は、前の見本のもの。

## 移行の試行のログの解析（`analysis/analyze_transitions.py`）

姿勢の移行の再生で行った試行のログから、移行ごと・部位ごとの動き出しの遅れ、動いていた時間、到達の時刻、完了と達成、二つの部位の関係、視野の内外、1 点だけを示す試行に対する延びの割合を求めて、条件ごとの表と図を出す。
**実機で取った人の追従ログでは、一度も動かしていない。**

| 確認 | 結果 | 証跡（ローカル、Git 管理外） |
|---|---|---|
| 合成のログでのテスト | 19 件すべて成功。アプリと同じ形式のログを作り、与えた値（遅れ、距離、時刻、視野の外の区間）から決まる答えと比べた | `python analysis/test_analyze_transitions.py` の出力 |
| わざと誤らせる確認 | スクリプトの写しに 22 個の誤りを 1 つずつ入れ、どれもテストが失敗して検出した（下の表） | 実行の出力 |
| アプリのログの見本 | 1 分の確認が保存した実施（合成入力、試行 5 本）を通して、表 8 つと図 5 枚が出た。合成入力の体は相手を追わずに動き続けるので、動き出しは「相手の動き出しの時点で、すでに動いていた」になり、遅れは空になる（意図どおりの扱い） | 実行の出力、`analysis/out/` に当たる作業用のフォルダ |
| 図の見え方 | 合成のログ（参加者 2 名、条件 4 つ）から出した図 5 枚を見た。条件の名前が長いときに重なったので、斜めに置くようにした | 作業用のフォルダの図 |

テストが使う答えは、解析のコードを使わずに求めている：相手とフォロワーの動きは同じ形（躍度最小の動き）なので、しきい値で決まる動き出しの遅れ方が同じになり、動き出しの遅れは与えた遅れに一致する。到達の時刻は、残りの距離が許容範囲に入る時点を、動きの式から求めた。

わざと入れた誤りと、失敗したテスト：

| 入れた誤り | 失敗したテスト |
|---|---|
| 速さを、二つのフレームの時間の差ではなく、窓の幅で割る | `test_windowed_speed_is_displacement_over_the_window` |
| 動いている区間の、継続時間の下限を外す | `test_runs_need_their_minimum_duration` |
| 相手の動き出しの時点で動いていた区間を、無いものとする | `test_movement_starts_after_the_origin…`、`test_onset_that_cannot_be_told` |
| 続く区間をつながない | `test_movement_starts_after_the_origin…` |
| 保持を求めない | `test_first_dwell_needs_the_whole_dwell` |
| 重なりを、長い方の動きで割る | `test_overlap_has_two_denominators`、`test_latency_movement_arrival_and_completion` |
| 遅れを、相手の同じ部位ではなく、移行の動き出しから数える | `test_latency_counts_from_the_leaders_same_part` |
| 制限の時間を、相手の動き出しから数える | `test_tolerance_that_is_never_met_and_limit_that_is_missed` |
| 到達を、許容範囲の 2 倍で判定する | `test_latency_movement_arrival_and_completion` ほか |
| 完了を、早い方の部位で決める | `test_latency_movement_arrival_and_completion` |
| やり直された回を集計に入れる | `test_which_trials_count…` ほか |
| 練習の試行を集計に入れる | `test_which_trials_count…` ほか |
| 延びの割合を、基準ではなく、その条件の値で割る | `test_increase_over_the_trials_that_show_one_point` |
| 全体の平均を、参加者の平均ではなく、全部の値の平均にする | `test_which_trials_count_and_how_participants_are_averaged` |
| 片目だけ外れた行も、既定で「外」とする | `test_point_lost_by_one_eye_only_counts_by_the_rule` |
| 表示された動き出しを、録画の 0.05 秒ぶん遅く取る | `test_latency_movement_arrival_and_completion` ほか 6 件 |
| 視野に戻った後の時間を、外に出た時刻から数える | `test_partner_point_leaving_and_coming_back_into_view` |
| 装置の時計を、セッションの時計に合わせない | `test_latency_movement_arrival_and_completion` ほか 6 件 |
| ピークの割合を 5 倍にする | `test_peak_fraction_goes_back_from_the_peak` |
| 高いしきい値の基準を、フォロワーの側だけ元のしきい値にする | `test_latency_counts_from_the_leaders_same_part` ほか |
| 目標を、移行の前の姿勢にする | `test_latency_movement_arrival_and_completion` ほか 4 件 |
| 頭の回転を、合計ではなく、始めと終わりの差にする | `test_rotation_path_and_keys` |

解析で、実際のデータでしか確かめられないこと（**未確認**）：

| # | 確かめること |
|---|---|
| 1 | 人のフォロワーの位置の雑音で、相手と同じしきい値（0.05 m/s）が誤って超えられないか。静止のあいだの揺れで「すでに動いていた」が多く出ないか |
| 2 | 体格の差と位置合わせのずれのもとで、許容範囲（0.05・0.10・0.15 m）に到達できるか（`error_min_m`） |
| 3 | 装置のタイムスタンプと受信時刻のずれの幅（`follower_clock_spread_ms`）が、遅れの差を読むのに十分小さいか |
| 4 | 描画の視錐台の内外と、HMD で実際に見える範囲の差 |
| 5 | 1 回の実施（数十試行）のログを読む時間（描画ログは試行ごとに数千〜数万行） |

## 実機でしか確かめられないこと

どれも**未確認**。

| # | 確かめること | 方法の例 |
|---|---|---|
| 1 | 自動で進むときの間（既定 5 秒）で、参加者が開始姿勢に戻れるか。合図が無くても、参加者が次の試行の始まりに備えられるか | HMD を着けて、`advance=auto` の系列を行う |
| 2 | 相手の 1 点だけを示す表示（自分の側 1 点／5 点）の見え方 | HMD で見る |
| 3 | 1 回の実施（数十試行）を通して、ログの書き込みと表示の更新頻度が保たれるか | 各試行の `meta.json` のフレームの間隔、実施のログ |
| 4 | 試行ごとの 3 秒の静止区間と開始姿勢合わせを数十回くり返したときの、実施にかかる時間と負担 | `session_trials.csv` の時刻 |
| 5 | 演者の静止の注意のしきい値（0.6 秒、1.2 秒）が、実際の演者の止まり方に合うか | 実機の録画を確認の窓で見る |
| 6 | 視野の見当の外にいた区間（出た所・入った所）が、HMD で実際に見える範囲での出入りとどのくらい違うか | 追従のログの片目ごとの可視の記録と比べる |

実機で確かめる手順：

1. 実機で、移行の録画を 1 本撮り、確認の窓で保存する。
2. その録画の名前で計画のファイルを書く（`Create Sample Plan` が作る見本を写して、`recording` と `first`・`last` を直す）。
3. `Build Sequence` で系列のファイルを作り、`Follow` の `Sequence` で実施する。
4. `python Tools/audit_sequence_logs.py <実施のフォルダ>` と、各試行に `python Tools/audit_transition_logs.py <試行のフォルダ>` を実行する。

## 既存のファイルへの変更

系列の処理は新しいファイル（`TrialSequences.cs`、`SequenceRunner.cs`、`SequenceSmoke.cs`、`SequenceBuildWindow.cs`、`SequenceTests.cs`、`audit_sequence_logs.py`）に置いた。既存のファイルで変えた所：

| ファイル | 変えた所 |
|---|---|
| `Runtime/SessionEngine.cs` | 次に開く試行に付ける項目（`NextTag`）を受け取り、`OpenTrial` で `meta.json` に書く。`Stop` で、試行の結果（終わりまで再生したか、有効か、閉じた時刻）を `LastOutcome` と `TrialsClosed` に出す。再生・位置合わせ・記録の処理は変えていない |
| `Runtime/SessionFiles.cs` | `SessionMetadata` に 7 項目（`session_id` ほか）を足した。`app_version` を `1.4.0` にした |
| `Runtime/ExperimentApp.cs` | 実施（`Sequence`）を持つ。`Update` で、進行のクラスの後に実施を進める。右ボタン＋Enter。設定の読み込みを、実施のあいだは拒む。終了時に実施のログを閉じる |
| `Runtime/OperatorPanel.cs` | `Follow` タブの再生の方式に `Sequence` を足し、その表示を足した。連続した再生と移行の再生の欄は、別の関数に移しただけで中身は同じ |
| `Runtime/QuickCheck.cs` | 1 分の確認に、系列の部分（`SequenceSmoke`）を足した。結果のファイルに 2 項目を足した |
| `Runtime/Transitions.cs` | `longStaticSeconds`、`hand_direction_angle_deg`、`hand_distance_ratio`、`excursions` を足した。`shortStaticSeconds` の既定を 0.6 にした。検出・止める点・再生の計算は変えていない |
| `Runtime/TransitionDemo.cs` | 見本の動きの開始の時刻と、録画の長さ（上の「見本の録画の変更」） |
| `Editor/TransitionCheckWindow.cs` | 設定の欄 1 つと、足した項目の表示 |
| `Editor/ProjectSetup.cs`、`ProjectSettings/ProjectSettings.asset` | 版を 1.4.0 にした |
| `Tests/EditMode/TransitionTests.cs`、`ContactTests.cs` | 版の期待値。静止の注意のテストでしきい値を明示した。テスト 4 つを足した |
| `Tools/audit_transition_logs.py` | 足した項目の照合 |

シーンのファイルは変えていない。位置合わせ（接触キャリブレーション、部屋への位置合わせ）と、片目ごとの可視の記録には手を入れていない。
