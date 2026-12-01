# 姿勢の移行の再生と、移行の録画の確認 検証記録

実施日：2026-12-01（JST）
対象：Unity 6000.3.24f1 / Windows x64 / `FullBodyFollow`、アプリの版 1.3.0
仕様：[`posture_transition_spec.md`](posture_transition_spec.md)

## 結果

移行の検出、確認の窓、移行の再生、ログを実装し、エディタ（合成の録画、モック）で確かめた。
**実機では確かめていない。** 実機の録画での検出のしきい値、HMD での止まり方・動き出しの見え方、静止の長さの妥当性は、下の「実機でしか確かめられないこと」に分けて書く。

検証は、プロジェクトの複製で行った（GUI の Unity が元のプロジェクトを開いていると、バッチモードがロックで失敗するため）。証跡のファイルは複製の中にあり、Git の管理の外にある。

## 確かめたこと

| 確認 | 結果 | 証跡（ローカル、Git 管理外） |
|---|---|---|
| EditMode | 106 件すべて成功（既存 85、追加 21） | 複製の `results.xml`（最終の実行） |
| わざと誤らせる確認 | 11 個の誤りを 3 回に分けて入れ、どれもテストが失敗して検出した（下の表） | 複製の `test_mutA.log`・`test_mutB.log`・`test_mutC.log` |
| 1 分の確認（バッチモード） | 成功（全体で約 70 秒）。既存の手順に続けて、見本の録画を作る → 検出して保存 → 移行の再生で追従 → ログの確認、を通した | 複製の `Logs/quick-check-result.json`、`smoke.log` |
| ログの照合 | `Tools/audit_transition_logs.py` が、1 分の確認の試行について成功（下） | 実行の出力 |
| 既存のログの照合 | `audit_smoke_logs.py`・`audit_contact_logs.py` が、列を足した後のログでも成功 | 実行の出力 |
| 確認の窓と `Follow` タブの見え方 | ウィンドウのあるエディタで開き、画面を撮って見た（速さの図、移行ごとの表、移行の再生の設定と試行中の状態の表示） | 複製の `Shots/` |
| Windows x64 のビルド | 成功（プレイヤーは起動していない） | 複製の `build.log` |

### テストと仕様の対応

| 仕様 | テスト（`Tests/EditMode/TransitionTests.cs`） |
|---|---|
| §4.1 速さ、限界ちょうどのフレーム | `SpeedIsDisplacementOverTheWindowAndTheWindowShrinksAtTheEnds` |
| §4.2 動いている区間 | `ExcursionsAboveTheThresholdShorterThanTheMinimumAreNotMovement` |
| §4.3 移行の区間、動いた部位 | `SampleRecordingGivesItsFourTransitionsAndMovedParts`、`OnsetsAndEndsFollowTheSpeedOfTheGeneratedMotion`、`ShortPausesJoinLongPausesSplitAndSmallMovesAreIgnored`、`RecordingThatEndsDuringAMoveOrHasNoneWarns` |
| §4.4 止める点 | `HoldPointsLieBeforeTheActivityAndHalfwayWhenTheStillnessIsShort` |
| §5.2 確認の項目 | `DistanceDirectionPathSeparationAndHeadChangeAreReported`、`OutsideIsDecidedInTheHeadFrameByTheTwoHalfAngles`、`SampleRecordingReportsTheHandLeavingAndReturning` |
| §4.1 再生と同じ位置と時刻 | `MotionTrackUsesTheSameTimesAndPositionsAsThePlayback` |
| §5.3 保存ファイル | `SavedFileReadsBackAndRefusesAnotherRecordingOrVertexDefinition` |
| §6.3 乱数、静止の長さ | `SplitMix64GivesItsPublishedValues`、`HoldsRepeatWithTheSeedStayInTheirRangeAndFollowTheFirstAndFinalSettings` |
| §6.2 時刻の対応 | `RecordingTimeStandsStillInHoldsAndAdvancesAtTheRateBetweenHoldPoints` |
| §6.4 設定 | `SettingsAndRangesOutsideTheirLimitsAreRefused` |
| §6・§7 追従への組み込みとログ | `TrialInTransitionModeFreezesThePartnerInHoldsAndWritesItsLogs`、`TrialStoppedEarlyMarksUnfinishedTransitionsAndOneStoppedBeforePlaybackWritesNoRows`、`AutomaticSeedIsDrawnPerTrialAndLogged`、`ContinuousPlaybackLogsTheRecordingTimeAndNoTransition` |
| §6.1 始めるときの条件 | `TransitionModeNeedsTheSavedFileOfThisRecordingAndVertexDefinition` |
| §7.3 既存の列の位置 | `EyeTests.RenderHeaderKeepsEarlierColumnsAndAppendsMatricesFlagsAndHeadRotation`（既存のテストを、列を足した形に合わせた） |

見本の録画の動き出しは、検出の関数を使わずに、作った動きそのものの速さがしきい値を超える時刻を 1 ms 刻みで求め、検出された時刻がその直後のフレームであることを確かめている。乱数は、別に計算した SplitMix64 の値（種 0 と 1234567 の最初の出力）と照合している。

### わざと誤らせる確認

複製のコードだけを書き換えて、テストを実行した。元のコードは変えていない。

| 入れた誤り | 失敗したテスト |
|---|---|
| 静止のあいだも録画の時刻を進める | `RecordingTimeStandsStill…` |
| 止める点のあいだの時間を「長さ × 倍率」にする | `RecordingTimeStandsStill…` |
| 動いている時間の下限を外す | `ExcursionsAboveTheThreshold…` |
| 位置の差によらず、どの部位も「動いた部位」にする | `ShortPausesJoin…` |
| 止める点を、活動の始まりの後ろに置く | `HoldPointsLie…`、`DistanceDirection…` |
| 乱数の定数を 1 だけ変える | `SplitMix64GivesItsPublishedValues` |
| 頭の後ろの点を視野の見当の内とする | `OutsideIsDecided…`、`SampleRecordingReportsTheHandLeavingAndReturning` |
| `completed` を常に 1 にする | `TrialStoppedEarly…` |
| 窓の端ちょうどのフレームを含めない | `SpeedIsDisplacement…`、`OnsetsAndEnds…` |
| 描画ログの状態を常に 0 にする／静止のあいだも相手を進めて表示する | `TrialInTransitionMode…` |

### 1 分の確認の試行と、ログの照合

1 分の確認は、見本の録画（移行 4 個）を、倍率 2.0、静止 0.3〜0.6 秒（最初の静止に 0.2 秒を足し、最後の静止は 0.4 秒）、種 20261201 で追従した。静止を短くしたのは、この確認だけの設定である。

`Tools/audit_transition_logs.py` の出力（最終の実行）：

```
移行 1〜4（4 個）、倍率 2.0、種 20261201、試行の長さ 7.747 s
静止の長さ（s）：0.510, 0.519, 0.464, 0.453, 0.400
描画フレーム 17318 行（相手を表示 9345 行、状態 [0, 1, 2]）、表示と録画の差の最大 0.0002 mm
静止の開始の事象 5、再開の事象 4、transitions.csv 4 行
検出：移行 4 個、移行にしなかった区間 0。保存された値と一致
照合に成功
```

照合は、アプリのコードを使わずに、種から静止の長さを作り直し、時刻の対応から `transitions.csv`・事象・描画ログの 3 列を作り直し、録画の生データから順運動学で 5 頂点を計算して表示した相手と比べ、移行の検出と確認の項目を計算し直す。

- 最初の実行で、照合が食い違いを 1 つ見つけた：静止の長さが 1.5×10⁻⁸ 秒ずれた。アプリは単精度の設定（0.3）を 10 進の値として使い（仕様 §0.2 の t）、ログの `meta.json` にはその値が 0.30000001192… と書かれるため。照合の側を、アプリと同じ読み方（有効 7 桁）に直した。アプリの計算は変えていない。
- 描画フレームの行数は、バッチモードでの値で、Quest Link の実効の更新頻度ではない。

### 検出の値（見本の録画）

作った動き（最小躍度の経路）の本当の動かし始めと、検出された動き出し：

| 移行 | 部位 | 動かし始め | 検出された動き出し | 差 |
|---|---|---|---|---|
| 1 | 右手 | 2.000 s | 2.133 s | 0.133 s |
| 2 | 右手 | 5.000 s | 5.100 s | 0.100 s |
| 2 | 左手 | 5.100 s | 5.200 s | 0.100 s |
| 3 | 右手 | 7.800 s | 7.867 s | 0.067 s |
| 4 | 右手 | 10.800 s | 10.883 s | 0.083 s |

- 速さのしきい値（0.05 m/s）で決める動き出しは、動かし始めより 0.07〜0.13 秒遅い。動きが遅い・小さいほど遅れが大きい。これは、しきい値で決める方式に付きもので、誤りではない。フォロワーの動き出しを同じ基準で求めれば、差は相殺される向きに働く。
- 止める点は、検出された動き出しの 0.2 秒前なので、この見本では、本当の動かし始めの 0.07〜0.13 秒前になる。

## 実機でしか確かめられないこと（未確認）

仕様 §10 と同じ。

| # | 確かめること | 方法の例 |
|---|---|---|
| 1 | 速さのしきい値（0.05 m/s）と継続時間が、実際の演者の静止中の揺れと動き始めに合うか | 実機の録画を確認の窓で見る。静止中の速さの大きさ、移行にしなかった区間の数、動き出しが目で見た動き始めとずれないか |
| 2 | 止める点（動き出しの 0.2 秒前）で止めたとき、止まる瞬間と動き出す瞬間が不自然に見えないか | HMD で移行の再生を見る |
| 3 | 演者が 1〜2 秒の静止を保てるか。静止のあいだの位置の流れがどのくらいか | 録画の静止の区間の、各頂点の位置の変化 |
| 4 | 視野の見当（±55°、±48°）と、HMD で実際に見える範囲の差 | 追従のログの片目ごとの可視の記録と、確認の窓の見当を比べる |
| 5 | 倍率を変えた再生が、動きとして不自然に見えないか | HMD で見る |
| 6 | 描画フレームの時刻と、時刻の対応の式の時刻の差 | 追従のログの描画の間隔 |
| 7 | 静止の長さ（2〜4 秒）で、フォロワーが次の移行の前に合わせ終えられるか | 追従のログ |

このほか、確かめていないこと：

- 確認の窓のボタンと `Follow` タブの欄を、手で操作すること（画面は撮って見たが、値は検証用のコードから入れた）。
- `Device` シーンでの動作。
- 実機の入力（REBOCAP）での移行の再生。合成の録画は、実機の入力では相手に選べない（既存の決まり）。

## 実機で確かめる手順（研究者が行う）

1. `Setup` を済ませ、`Record` で移行の録画を撮る（仕様 §3。最初の姿勢を取ってから記録を始め、姿勢ごとに 1〜2 秒止まる）。
2. メニュー `Full Body Follow > Transitions > Check Recording` で録画を選び、`Read vertex definition` で頂点の定義を読み、`Analyze`。移行の数と動いた部位が意図どおりか、注意が出ていないか、速さの図で、静止の区間がしきい値（点線）の下にあるかを見る。
3. よければ `Save transitions.json`。
4. `Follow` で録画を選び、`Posture transitions` にして `Prepare following`。HMD で、相手が止まり、動き出す様子を見る。
5. `STOP AND SAVE` の後（または終わりまで再生した後）、`Last session` のフォルダについて次を実行する。

```
python Tools/audit_transition_logs.py "<Last session のパス>"
```

「照合に成功」と出れば、ログの時刻と表示が、仕様の式のとおりであることが確かめられる。

## 既存のファイルに加えた変更

| ファイル | 変えたところ |
|---|---|
| `Runtime/SessionEngine.cs` | 追従の開始を、録画の読み込みと試行の準備に分けた（中身は同じ）。移行の再生の開始（`BeginTransitionFollowing`）、再生中の時刻の対応と事象、停止時の `transitions.csv` の書き出し、描画ログの 3 項目 |
| `Runtime/SessionFiles.cs` | `app_version` を `1.3.0` に。`meta.json` の項目 6 つ、描画フレームの項目 3 つ、`render_frames.csv` の末尾の 3 列 |
| `Runtime/Models.cs` | 設定に `transition` を足し、範囲の検査に加えた |
| `Runtime/OperatorPanel.cs` | `Follow` タブに、再生の方式の切り替え、移行の再生の設定、試行中の状態の表示。整数の欄の読み取り |
| `Runtime/QuickCheck.cs` | 1 分の確認に、移行の部分の呼び出しと、結果の項目 2 つ |
| `Editor/ProjectSetup.cs`、`ProjectSettings/ProjectSettings.asset` | 版の番号 |
| `Tests/EditMode/EyeTests.cs` | 描画ログの列のテストを、末尾の 3 列を含む形に |
| `Tests/EditMode/ContactTests.cs` | 版の番号の期待値 |

シーンのファイルは変えていない。
