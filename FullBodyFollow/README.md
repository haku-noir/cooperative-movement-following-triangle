# FullBodyFollow

全身5点（頭・両手・両足）の記録・再生・追従を行う PC VR アプリです。
要求仕様は [`../docs/fullbody_follow_spec.md`](../docs/fullbody_follow_spec.md) と、立体視のロバスト性の予備実験の追補 [`../docs/stereo_robustness_pilot_spec.md`](../docs/stereo_robustness_pilot_spec.md)。旧 `My project` の実装には依存しません。

## 環境と開き方

REBOCAP C# SDK v2 はリポジトリに含めていません（配布物にライセンスの記載がなく、再配布できるか分からないため）。
初めて開く前に、このフォルダで `powershell -ExecutionPolicy Bypass -File .\Tools\Install-RebocapSdk.ps1` を実行してください（実行ポリシーはこの1回だけ緩めます）。
公式の `csharp_sdk_with_demo_v2.zip` をダウンロードし、SHA-256 が検証済みの版と一致することを確かめてから、`RebocapWsSdk.cs`（`IDisposable` の追加パッチを適用）と Windows x64 DLL を `Assets/ThirdParty/Rebocap` に置きます。これらは Git の管理外です。
手でダウンロードした zip は `-Archive <zip>` で、入っているかの確認だけは `-Check` で行えます。SDK がないとスクリプトがコンパイルできず、モックも動きません。

Unity Hub でこのフォルダを追加し、**6000.3.24f1** で開きます。
Windows Standalone x64 / Direct3D 11 / Built-in Render Pipeline、OpenXR 1.18.0、XR Management 4.6.1、Input System 1.20.0 を使用します。
Meta XR SDK、UniVRM、REBOCAP Unity SDK は使用しません。

`Full Body Follow > Generate Device and Mock Scenes` でシーンを再生成・検査します。
- `Assets/FullBodyFollow/Scenes/Device.unity`：実機用。ビルドに含まれるシーン。
- `Assets/FullBodyFollow/Scenes/Mock.unity`：エディタ用。HMD と REBOCAP なしで使用可能。

XR は実機シーンの起動時にアプリが初期化します。XR Management の自動初期化は OFF です。
モックシーンでは XR を起動せず、PC のカメラを使用します。

## 1分で確認

`Full Body Follow > One Minute Check (record then follow)` を実行してください。
シーン生成 → Play → 合成入力 → 3秒位置合わせ → 3秒開始姿勢 → 約5秒記録 → 保存・読込 → 3秒開始姿勢 → カウントダウン → 追従 → ログ保存 → 接触キャリブレーション（1 人で行う方式、11 の姿勢）→ 推定の適用を自動で行います（全体で 1 分ほど）。
追従中は、予備実験用のプリセット「点＋線＋中点」を両側に適用し（見分けやすいよう色も変えます）、モックの視点を回して、頂点と中点が模擬の左右の目の視錐台を出入りするようにします。
接触キャリブレーションの前に、姿勢の移行の確認も行います（見本の録画を作る → 移行を検出して保存 → 静止を挟んだ移行の再生で追従 → そのログ）。
続けて、試行の系列の確認を行います（見本の計画から系列のファイルを作る → 実施を開く → 行を順に行う。休憩と、最後の試行のやり直しを含む → 実施のログ）。全体は 1 分半ほどになります。
接触キャリブレーションでは、合成入力の体がアプリの骨格と既知の量だけ違うので、保存された推定がその差を返すことを確かめます。
成功・失敗は Console と `Logs/quick-check-result.json` に出ます。描画画像は `Logs/mock-mirror.png` です。
試行の順の無作為化や、追従誤差の解析は行いません。

## 実機のセットアップ

1. Meta Quest Link アプリで Quest 3 を接続し、Meta Quest Link をアクティブな OpenXR ランタイムにします。
2. REBOCAP クライアントを **PC モード**で起動し、動作キャリブレーションを済ませます。原点の自動リセット・胸ダブルタップリセットは OFF にします。
3. `Device` シーンを再生し、PC の左パネル `Setup` で体格と入力設定を指定します。
   `Setup` の上半分に、毎回の作業が 1〜7 の順（設定の読み込み → 体格 → 入力と接続 → クライアント設定 → 接触キャリブレーション（任意）→ 骨格の登録 → 位置合わせ）で並んでいます。たまにしか変えない項目は、その下の折りたたみ（`[+]` を押すと開く）に入っています。パネルの一番下に出力先と直前の保存先（`Last session`）があり、`Copy` でパスをコピー、`Open` でフォルダを開けます。
4. 身長・肩幅・腰幅・上腕・前腕・手・大腿・下腿・足首高さ・足長・足幅・脊柱区間・首頭間などを **m 単位の実測値**で入力し、`Build 24 offsets` を押します。
   または、保存済みの `Skeleton` JSON を読み込みます。`offsets[0]` はゼロ、残り23個は Tポーズでの親関節からのベクトルです。
   各幅は左右全幅、`collarWidth` は左右 Collar 関節間の幅、`collarRise` は Spine3→Collar の上向き距離、`shoulderRise` は Collar→Shoulder の上向き距離です。
   `hipDrop` は Pelvis→Hip の下向き距離、`ankleToToe` は Ankle→Foot の前向き距離、`heelBehindAnkle` は足首から踵後端までの後ろ向き距離です。
   寸法入力からは左右対称の骨格を作ります。非対称な骨格は24 offsetの JSON で指定できます。
   関節の間の長さは体の外から測りにくいので、**体表の目印から入れる方法**があります。下の方の「Body measurements by hand」を開いて「Enter surface landmarks here」を ON にし、床からの高さ（外くるぶし A・膝の関節のすき間 B・大転子 C・第 7 頸椎 D・肩峰 E・耳の穴 F・身長）、左右の幅（肩峰・上前腸骨棘・鎖骨の内側の端）、メジャーの長さ（上腕・前腕・手・足）を入れて「Compute the 22 fields and build 24 offsets」を押します。
   入力は、ブラウザの入力ツール [`Tools/body_measure.html`](Tools/body_measure.html) が便利です。ダブルクリックで開き、図を見ながら入力して「エクスポート」で JSON を保存し、`Setup` の「Landmarks JSON」にそのファイルを指定して（エディタでは `Browse…` で選べます）「Import landmarks JSON」を押します。エクスポートしたファイルはリポジトリに入れないでください。
   目印の探し方、換算の式、取り決め（背骨の 4 等分など）は仕様書 §2.4.1 を参照してください。どこを測るかの図は [`../docs/images/body_landmarks.svg`](../docs/images/body_landmarks.svg) です。
5. `Connect input` を押します。ポートは既定7690。クライアントでポートが繰り上がった場合は合わせてください。
   `SDK connection id` は既定の 1 のままにします。クライアントは同じ番号の接続を 1 つしか受けず、0 はクライアント自身の 3D 表示が使っています。`Open returned 3` が出たら別の番号にします。
6. 実機で四元数の成分順・Local/Global・軸方向を確認します。未確認時は `Check > Start diagnostic raw capture` で生データを保存できます。
7. クライアント設定のチェックリストを入力します。`Read REBOCAP client settings` を押すと、クライアントの保存ファイルから読めた項目が入ります（読めなかった項目は下に表示されます）。クライアントの画面と見比べ、残りを手で入れてから `I checked these values in PC mode` にチェックします。登録 axes を明示し、`Register measured skeleton + 12 foot contacts` を実行します。
8. 仕様書 §10 の確認後にだけ、成分順等と骨格登録の「verified」にチェックし、確認内容を保存します。未確認のまま本番の記録・追従は開始できません。
   **接触キャリブレーション（手順 5、任意）**は、登録の前に行います。体の 2 点を実際に接触させ、計算した体でも同じ 2 点が一致するように、区間の長さ（既定では肩幅・鎖骨の高さ・上腕・前腕・手・腰幅）を推定します。
   - ノギスで測った手の厚み（中指の付け根の関節の位置で、手の甲から手のひら）と足首の幅（内くるぶしから外くるぶし）を m で入れます。体格の JSON に入っていれば、読み込んだ値が入っています。
   - `Start contact calibration` を押すと、手順が 1 つずつ開きます（合掌 6 つ、手のひらを頭のてっぺんに 2 つ、内くるぶしどうし、手のひらを外くるぶしに 2 つ）。「手のひら」は中指の付け根の関節の手のひら側です。
   - 実験者がいるとき：被験者が姿勢を保ったら `Capture`（RMB + C）。動いていると採られず、理由が出ます。`Skip`（RMB + X）で飛ばし、`Back`（RMB + Z）か表の `redo` でやり直します。
   - 1 人で行うとき：`Solo` にチェックして始めます。5 秒後に最初の手順が開き、姿勢を取って 2 秒静止すると自動で採られます（音が鳴り、画面右に手順と残りの秒数が大きく出ます）。
   - 表に、接触ごとのすき間（実測の長さで → 推定の長さで）と、寸法ごとの実測値 → 推定値が出ます。おかしな接触は `use` を外すと推定から外れます。
   - `STOP AND SAVE` で保存し、`Apply the estimated lengths` で骨格に適用します。適用すると登録と位置合わせが未実施に戻るので、続けて手順 6・7 を行います。`Back to the measured lengths` で実測値に戻せます。
   - 接触で決まらない寸法の組み合わせは実測のまま残ります。定義・推定の方法・限界は仕様書 §2.4.2。
9. 床の開始位置で正面を向いて `Align to HMD` を押し、3秒静止します。鉛直位置は変換しません。途中でやめるときは `CANCEL ALIGNMENT` を押します。
   HMDなしの演者は、同じ部屋の座標に対応する X / Z / yaw を実験者が入力し `Apply manual alignment` を押します。
10. `Save settings` と `Save skeleton` で JSON を保存します。次回は `Load settings` から読み込みます。接続・登録・位置合わせは各セッションで行います。

実測がない区間の体格比は未承認のため補完しません。`Mock` の数値はテスト専用で、人の測定には使用できません。
実機検証結果は自動的には確定しません。詳細と残項目は仕様書 §10 を参照してください。

## 記録・追従

- **Record**：演者IDとHMD着用の有無 → `Prepare recording` → 3秒静止 → `Start motion recording` → マーカー → `STOP AND SAVE`。
- **Follow**：被験者ID・試行番号 → 録画を選ぶ → 再生区間を秒で入力 → 配置方式 → `Prepare following`。
  開始姿勢の3秒間とカウントダウン中は相手を表示しません。開始姿勢合わせは骨盤の水平位置と yaw のみで、鉛直移動・拡大縮小はしません。
- **Display**：自分／相手の側全体、各5頂点、各10辺、各辺の中点のマーカー（10個）、中点を結ぶ線（外周で隣り合う辺の中点どうしを結ぶ5本）を独立に切替できます。連動は表示ON/OFFのみで、色は側ごとに設定します。
  中点のマーカーの色は側の色とは別の設定値です（初期値は側の色と同じ）。側の色を変えても中点のマーカーの色は変わりません。中点を結ぶ線は辺と同じ太さ・同じ色です。
  組込みプリセットは点のみ・外周・全辺・なしと、予備実験用の5つ（点のみ／線のみ／線＋中点／点＋線／点＋線＋中点）。どれも選択中の側に適用します（連動中は両側）。任意の表示状態と色を JSON に追加・保存できます。
  試行中のON/OFF・色変更は時刻と変更後の全状態を事象ログに残します。床・寸法の変更は試行外に限定します。
- **Check**：生の24四元数、骨盤位置、接地点、コールバックスレッド番号を確認し、診断ログを保存します。
  診断ログは、エディタの `Setup` で入力を `File` にして、そのフォルダを指定すると再生して見直せます（`recordings/`・`contacts/` のフォルダも同じ）。追従の相手に選べるのは `recordings/` の録画だけです。

### 姿勢の移行の録画と再生

静止した姿勢から次の姿勢へ移る動き（移行）を、静止を挟んで再生する方式です。仕様は [`../docs/posture_transition_spec.md`](../docs/posture_transition_spec.md)。

1. **撮る**：`Record` で、演者が最初の姿勢を取ってから記録を始めます。最初の姿勢で 1 秒以上止まってから動き始め、移行と移行のあいだは全身を約 1 秒（0.6〜1.2 秒）止めます（0.5 秒より短いと、前後の動きが 1 つの移行になります）。最後の姿勢でも 1 秒以上止まってから `STOP AND SAVE`。1 本に何個の移行を入れても構いません。
2. **確かめて保存する**：メニュー `Full Body Follow > Transitions > Check Recording` を開き、録画のフォルダを選んで `Analyze`。移行ごとに、動いた部位、部位ごとの動き出しと動き終わり、動き出しのそろい方、距離と向き、両手の離れ（頭から見た角度）、両手がどちらも動いたときの二つの動きのなす角と距離の比、視野の外に出る区間（録画の頭の位置と向きから見た見当）が出ます。その下に、視野の見当の外にいた区間ごとに、出た時刻と入った時刻、外にいた時間、出た所と入った所の距離が出ます（外で止まって次の移行で戻る動きも、1 つの区間として出ます）。静止が 0.6 秒より短い移行と 1.2 秒より長い移行には、注意が出ます（しきい値は設定で変えられます）。上の図は部位ごとの速さです。意図どおりなら `Save transitions.json`（録画のフォルダに 1 ファイル足すだけで、元のファイルは変えません）。
   頂点の定義（手首か手か、など）は、追従のときの設定と同じにしてください。`Read vertex definition` で設定ファイルから読めます。違うと、追従を始めるときに拒まれます。
3. **追従する**：`Follow` で録画を選び、`Posture transitions` に切り替えます。使う移行の範囲（何番目から何番目まで）、再生の倍率、アプリが足す静止の範囲（既定 2〜4 秒。移行ごとに無作為）、乱数の種（−1 で試行ごとに新しい種）を確かめて `Prepare following`。
   相手は、移行の動き出しの直前で止まり、足した静止の後に動き出します。演者が止まっていた区間は録画どおりに流れます。フォロワーへの合図（音・表示）はありません。
4. **ログ**：試行のフォルダに `transitions.csv`（移行ごとに、静止の長さ、再開・動き出し・動き終わりの時刻を、録画の時刻とセッションの時刻で）と、使った区間の写し `leader_transitions.json` が加わります。`events.csv` には予定の全体（`transition_schedule`）と、静止の開始・再開が入ります。`render_frames.csv` の末尾の 3 列（`playback_rec_time_s`、`transition_index`、`transition_phase`）で、描画フレームごとに、表示した録画の時刻と、静止中か再生中かが分かります。

`Full Body Follow > Transitions > Create Sample Recording` は、4 つの移行を含む合成の録画を作ります（エディタの確認専用。合成・ファイル入力のときだけ追従の相手にできます）。

### 試行の系列

姿勢の移行の再生の試行を、前もって決めた順に、試行ごとの表示・録画と移行の範囲・倍率・静止の範囲・種で進める方式です。仕様は [`../docs/trial_sequence_spec.md`](../docs/trial_sequence_spec.md)。

1. **計画を書く**：CSV を 1 つ書きます。1 行が 1 試行か 1 回の休憩で、行の順が行う順です（道具は並べ替えません）。
   - 列：`block`（ブロックの番号）、`kind`（`practice`・`main`・`rest`）、`condition`（条件の名前。ログに書くだけ）、`display`（表示の名前）、`recording`（録画のフォルダの名前）、`first`・`last`（使う移行の番号）、`rate`（倍率）、`hold_min_s`・`hold_max_s`（アプリが足す静止の範囲）、`seed`（空なら道具が決める）、`note`。
   - 見出しの行より上に、設定を `名前=値` で書けます：`seed_mode`（`item`＝同じ録画の同じ移行の範囲には同じ種／`row`＝行ごとに別の種）、`advance`（`manual`＝試行ごとに実験者が始める／`auto`＝ブロックの中は自動で進む）、`auto_gap_s`、`first_hold_extra_s`、`final_hold_s`。
   - 表示の名前：`points`（両側とも 5 点）、`outline`（相手に外周の辺 5 本を足す）、`all_edges`（相手に辺 10 本を足す）、`single_<部位>_self1`（相手も自分もその 1 点だけ）、`single_<部位>_self5`（相手はその 1 点、自分は 5 点）。`<部位>` は `head`・`lhand`・`rhand`・`lfoot`・`rfoot`。
   - `Full Body Follow > Sequences > Create Sample Plan` が、見本の録画と、それを使う見本の計画（`plans/sample_plan.csv`）を作ります。
2. **系列のファイルを作る**：メニュー `Full Body Follow > Sequences > Build Sequence` で、計画のファイル、参加者の番号、元の種を入れて `Build`。計画の誤り（何行目か）、録画や移行の範囲の誤りがあれば、ここで出ます。行ごとの種と、再生の時間の見込みを確かめて `Save`（`sequences/<参加者の番号>_<計画の名前>_<元の種>.json`）。同じ入力からは、同じファイルができます。
3. **実施する**：`Follow` で `Sequence` に切り替え、系列のファイルを指定して `Open session`。録画と区間のファイルが、系列を作ったときのままかを確かめてから始まります。
   - `Start trial`（RMB + Enter）で、いまの行の試行が始まります（3 秒の静止 → カウントダウン → 再生）。終わりまで再生すると次の行へ進みます。`STOP AND SAVE` で止めた試行は、同じ行にとどまります（次に始めると、その行の 2 回目になります）。
   - 休憩の行では `End the rest`（RMB + Enter）で次へ進みます。`Redo the last trial` で直前の試行をやり直し、`Skip this row` で飛ばし、`Go to that row` で行を指定して移れます。
   - `advance=auto` の計画では、同じブロックの中で、終わりまで再生した有効な試行の後だけ、`auto_gap_s` 秒後に次の試行が自動で始まります。ブロックの変わり目、休憩、止めた試行・無効な試行の後は、実験者の操作を待ちます。
   - `Close session` で実施を閉じます。表示と、移行の再生の設定は、実施の前の状態に戻ります。
4. **ログ**：`sessions/<参加者の番号>_<UTC>_<suffix>/` に、使った系列の写し `sequence.json`、試行の回ごとに 1 行の `session_trials.csv`（条件の名前、表示の名前、何回目か、結果、試行のフォルダ）、`session_events.csv`、`session.json` が残ります。各試行の `meta.json` にも、実施のフォルダの名前、行の番号、ブロック、条件の名前、表示の名前、何回目かが入ります。
5. **解析**：`python ../analysis/analyze_transitions.py --session <実施のフォルダの名前>` が、移行ごと・部位ごとの動き出しの遅れ、到達の時刻、完了と達成、視野の内外などを、条件ごとの表と図にします。量の定義は [`../analysis/README_transitions.md`](../analysis/README_transitions.md)。

操作パネルは PC に表示します。右側はHMDと同じ位置・向きから描くデスクトップ用ビューです。
ステレオ画像そのものの転送ではなく、同じシーンの単眼再描画です。
HMDには操作パネル・ドリフト警告を表示しません。

キー操作はテキスト入力との衝突を避けるため、**マウス右ボタンを押しながら**行います。

| キー | 操作 |
|---|---|
| R | 記録の準備／静止完了後の動作開始 |
| Space | 停止・保存 |
| M | マーカー |
| C / X / Z | 接触キャリブレーション中：取得／飛ばす／1 つ戻る |
| Enter | 系列の実施中：いまの行の試行を始める／休憩を終える |
| 1〜4 | 選択側の組込みプリセット（点のみ・外周・全辺・なし） |
| 5〜9 | 選択側の予備実験用プリセット（点のみ／線のみ／線＋中点／点＋線／点＋線＋中点） |
| Tab / O / T | 自分・相手の選択／側全体ON/OFF／連動 |
| H・J・K・N・B | 頭・左手・右手・左足・右足 |
| F1〜F10 | パネルと同じ順の10辺 |
| Shift ＋ F1〜F10 | 同じ順の辺の中点のマーカー |
| Ctrl ＋ F1〜F5 | パネルと同じ順の、中点を結ぶ線 |
| WASD / Q・E / マウス | モックのみ：移動／上下／視点回転 |

## 入力源とファイル

REBOCAP・合成（Tポーズ／正弦波／足踏み）・録画ファイル入力は同じ下流処理を使用します。
合成入力は、接触キャリブレーションの間だけ、開いている手順の姿勢を取ります。
合成とファイル入力はエディタ専用です。実機の受信データはコピーしてロック付きキューに入り、メインスレッドですべて取り出されます。
表示は最新の受信フレームを使用し、平滑化・予測はしません。

出力先はパネルに表示される `Application.persistentDataPath`（Windows の標準設定では `%USERPROFILE%/AppData/LocalLow/DefaultCompany/FullBodyFollow`）です。
- `recordings/<id>/`：`meta.json`、`rebocap_frames.csv`、`render_frames.csv`、`events.csv`
- `trials/<participant>_<index>_<UTC>_<suffix>/`：同じ4ファイル。姿勢の移行の再生で行った試行には、`transitions.csv` と `leader_transitions.json` も入る
- `recordings/<id>/transitions.json`：その録画の移行の区間と確認の結果（`Check Recording` で保存したときだけ）
- `sequences/<participant>_<計画の名前>_<元の種>.json`：系列のファイル（`Build Sequence` で保存したときだけ）
- `sessions/<participant>_<UTC>_<suffix>/`：系列の 1 回の実施。`sequence.json`、`session.json`、`session_trials.csv`、`session_events.csv`。試行そのものは `trials/` に入る
- `diagnostics/<UTC>_<suffix>/`：実機の初期検証用。同じ4ファイル、測定用とは区別
- `contacts/<UTC>_<suffix>/`：接触キャリブレーション。同じ4ファイルと `contacts.json`（設定、実測の寸法、接触ごとのフレームとすき間、推定。仕様書 §6.3）。測定用とは区別

生CSVの四元数は受信した順のままです。末尾に `callback_thread_id` を追加しています。
録画には開始前の静止区間も保存します。再生時刻0は `recording_motion_start_tp_ms` で示す動作開始で、開始姿勢は別途メタデータに保存します。
試行の最初の表示が直前の受信フレームを使用する場合に備え、そのフレームも先頭に保存します。描画ログから参照できない受信フレームを作らないためです。
再生用5頂点は録画側の骨格と四元数解釈、現在の共通頂点定義から再計算し、`tp_ms` の間で線形補間します。
重複・逆行する `tp_ms` は元データを保持したまま再生を拒否します。

`render_frames.csv` の `source_frame_index` は表示に使ったREBOCAPフレームを示します。
`self_shown` / `other_shown` と表示状態番号を併記し、要素単位の表示は開始設定＋変更事象から復元できます。
追従ログの5頂点は配置後の値です。非表示時にも計算値を残し、表示有無はフラグで区別します。
時刻は同一セッションの Stopwatch、HMD姿勢・頭部差・平均／最大フレーム間隔も保存します。

`render_frames.csv` の末尾には、片目ごとの記録があります（`eyes_valid`、左右の目の視点行列 `left_view_m00`…・射影行列 `left_proj_m00`…、内外フラグ `<目>_in_<側>_<点>`）。
フラグは、その行の行列とその行の5頂点（中点は両端の平均）から計算した「点が描画の視錐台の内（1）か外（0）か」で、表示の ON/OFF とは無関係に15点すべてに付きます。
HMD のレンズ越しに実際に見える範囲は描画の視錐台より狭く、その差は実機で確かめる必要があります。行列の取得元は `meta.json` の `eye_source`（実機 `xr_stereo_camera`／モック `mock_offset_from_camera`）です。
モックの左右の目は、カメラから左右に `mockEyeSeparation`／2 ずらした2視点で、実機の左右非対称の視錐台は再現しません。列の定義は追補の §6 を参照してください。

その後ろに、頭の向きの差があります（`rebocap_head_qx`〜`qw`：部屋の座標での REBOCAP の頭の関節の回転、`head_yaw_delta_deg`：HMD の yaw − REBOCAP の頭の yaw、`head_angle_delta_deg`：2つの回転の間の角度）。
値が無い行は `NaN` です。yaw の差は操作パネルの上部にも表示します。位置合わせの直後はほぼ 0 で、REBOCAP の方位のドリフトがここに現れます。定義は仕様書 §3.3・§7.2。
停止した試行が無効でも削除しません。未完了の場合は `completed=false` が残ります。

## 検証とビルド

- `Window > General > Test Runner > EditMode`：FK、座標合わせ、頂点定義、表示状態（中点のマーカー・中点を結ぶ線・プリセットを含む）、片目ごとの記録、記録往復、補間、キュー、無効化、接触キャリブレーションなど。
- `Full Body Follow > Validate Basic Project Settings`：Windows/OpenXR/Input System の検査。
- `Full Body Follow > Build Windows x64 Player`：`Builds/Windows/FullBodyFollow.exe`。
- `Full Body Follow > One Minute Check (record then follow)`：モックの統合確認。
- PowerShell `./Tools/Validate.ps1`：SDK の確認→EditMode テスト→統合確認→Windowsビルドを順に実行。
- Python `python ./Tools/audit_smoke_logs.py`：直近のモック確認の生ログ・描画ログ・補間・表示状態を照合。片目ごとの内外フラグを、記録した行列と位置から計算し直して照合し、「辺の両端が外・中点が内」の行数を報告。
- Python `python ./Tools/audit_contact_logs.py [contacts/ の下の 1 フォルダ]`：接触キャリブレーションの記録から、アプリのコードを使わずにすき間と推定を計算し直し、保存された値と照合。フォルダを省くと直近のモック確認の記録を使う。`--min-sensitivity`・`--estimate`・`--exclude` で条件を変えて推定し直せる（そのときは照合せず、結果を表示する）。フォルダには書き込まない。
- Python `python ./Tools/audit_transition_logs.py [trials/ の下の 1 フォルダ] [--recording <録画のフォルダ>]`：姿勢の移行の再生で行った試行のログを、アプリのコードを使わずに計算し直して照合。種からの静止の長さ、移行ごとの時刻、描画ログの 3 列、静止中に相手が動いていないこと、表示した相手が録画の同じ時刻の 5 頂点と一致すること、録画からの移行の検出（両手の動きのなす角と距離の比、視野の見当の外にいた区間、静止の注意を含む）。フォルダを省くと直近のモック確認の試行を使う。フォルダには書き込まない。
- Python `python ./Tools/audit_sequence_logs.py [sessions/ の下の 1 フォルダ]`：系列の実施のログを、アプリのコードを使わずに計算し直して照合。計画の行からの行と種、表示の名前からの表示の状態、試行ごとの表と各試行の `meta.json`（行の項目、開始時の表示、移行の再生の設定）、事象の順と、自動で始まった試行の条件。フォルダを省くと直近のモック確認の実施を使う。フォルダには書き込まない。
- Python `python ./Tools/audit_device_logs.py <ログのフォルダ>`：**実機で取ったログ**（`diagnostics/`・`trials/`・`recordings/` の下の 1 フォルダ）の片目ごとの記録を点検。目の行列が入っているか（P1）、同じ行の HMD の姿勢と同じ時点のものか（P2。頭を速く回した区間が要る）、射影行列が左右非対称で一定か（P3）、内外フラグが行列と一致するかを判定し、描画フレームの間隔（P6）を数値で出す。`--baseline <古いログのフォルダ>` で間隔を並べて比べる。ログのフォルダには書き込まない。P4・P5 は判定しない。

検証結果は [`../docs/fullbody_follow_verification.md`](../docs/fullbody_follow_verification.md) と、姿勢の移行については [`../docs/posture_transition_verification.md`](../docs/posture_transition_verification.md)、試行の系列については [`../docs/trial_sequence_verification.md`](../docs/trial_sequence_verification.md) を参照してください。実機確認はユーザーの指示により後日実施します。

`Library`、`Logs`、`Builds`、REBOCAP SDK と実験出力は Git 管理から除外します。実測体格や被験者設定をリポジトリに追加しないでください。
