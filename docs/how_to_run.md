# 実行方法（入口）

最終更新：2026-11-18

目的で選んでください。

| | 方法 | 所要 | HMD | 用途 |
|---|---|---|---|---|
| **見え方確認** | Quest Link・短い試行 | 約 1 分 | 必要 | **3 条件の見え方を見比べる** |
| **A** | エディタだけ | 約 1 分 | 不要 | フローが通るかの確認 |
| **B** | Quest Link・本番の長さ | 約 5 分 | 必要 | トラッキング範囲の確認、パイロット |
| **C** | APK ビルド | 数分 | 必要 | **本番の実験** |

---

## 先に 1 つだけ必須の作業

**`Following Triangle > Device (Quest) > Configure Project For Quest`**

`handTrackingSupport` が `ControllersOnly` のままだと `OVRSkeleton` が骨格データを
返さず、**V1/V2（両手の頂点）が取れません**（仕様書 §1, §2.3）。
AndroidManifest のハンドトラッキング許可も同時に付与されます。

実行後に **`Verify Quest Configuration`** で確認してください。
B（Link）では以下の 2 項目が NG のままでも動きます。C（APK）では両方必要です。

- `アクティブなビルドターゲット` → Android に切替（§C-1）
- `§1 OpenXR ローダー資産` → XR Plug-in Management の Android タブ（§C-2）

> **Link で動いても APK で動くとは限りません。**
> Link 経由ではハンドトラッキングの権限を PC 側のランタイムが扱うため、
> manifest の不備が症状として現れません。

---

## 手の頂点はコントローラから取ります（2026-10-16 変更）

ハンドトラッキングの処理負荷が大きいため、**V1 / V2 を左右コントローラの追跡原点から
取る**ようにしました。`ExperimentSettings` の `Vertex Input Source` で切り替えます。

| | `Controllers`（既定） | `HandTracking` |
|---|---|---|
| 頂点の位置 | コントローラ追跡原点（握った拳のあたり） | 中指 MCP（§2.3 既定） |
| 信頼度 | 位置が有効 / 無効の 2 値 | Low / High の 2 段 |
| カメラ視野外 | **IMU で追跡が続く** | 外挿になる（§7.1 の制約） |
| 処理負荷 | 小さい | 大きい |

どちらも §2.1 の「手首または MCP」の幅に入りますが、**同じ点ではありません**。

> **演者 A と被験者 B は必ず同じ入力源で測ってください。**
> 混ぜると追従誤差に系統的なオフセットが乗ります。
> 記録には必ず残るので、後から判別できます。
>   CSV ヘッダ      `# vertex_input_source`
>   録画 JSON       `metadata.vertexInputSource`
>   合成刺激        `SYNTHETIC`（実機の記録と区別するため）

### 副作用：§7.1 の最大の制約が緩みます

仕様書 §7.1 は「B が頭部を大きく動かすと手がカメラ視野外に出る。これにより検証可能な
運動振幅が物理的に制限される」を**実験を破綻させうる制約**として挙げていました。
コントローラは IMU を併用するため視野外でも追跡が続き、この制約が大幅に緩みます。
パイロット（§9）で確定する運動振幅の安全範囲が広がります。

### 両手がふさがる点は変わりません

被験者が両方のコントローラを持つため、**ボタンは被験者が押します**（§5.4 の
「被験者ペース」と整合します）。中断（B / Y）だけは実験者が声をかけて押させるか、
`ExperimentDevice` を開いている PC 側で Play を止めてください。

記録モード（演者 A）では、**区間マーカーも演者自身が押します**。トリガーを引く動作で
コントローラがわずかに動くため、マーカーの前後 1 フレーム程度は解析から外すのが安全です。

### シーンの作り直しが必要です

**`Following Triangle > Device (Quest) > Build Device Scenes`**（と、見え方確認用なら
`Build Preview Scene`）を実行し直してください。

`Controllers` のときは **OVRHandPrefab をシーンに置きません**。`OVRHand` と
`OVRSkeleton` は毎フレーム更新され骨格取得そのものが重いので、置いたままでは
負荷を落とす目的を果たせません。Console に入力源が出ます。

---

## 自分と相手の色（2026-10-27 変更）

| 項目 | 既定 |
|---|---|
| `Self Color` | **黒** `(0, 0, 0)` |
| `Other Color` | **白** `(0.95, 0.95, 0.95)` |

辺も頂点と同じ色になります。色以外（頂点球の大きさ・線幅・辺の有無）が自他で
変わる経路はありません（§4.3 の「自他非対称にしてはならない」は辺の有無の要求）。

### これは仕様書からの逸脱です

§0.3 は「自己と相手の色差表示」を**実験 2 の要因としてスコープ外**と明記し、
§4.2 も「実験1では自他同色。色差は実験2の要因」としています。

記録に残るので後から判別できます。
  CSV ヘッダ `# distinguish_self_and_other_by_color`

**`Distinguish Self And Other By Color` を off にすると自他とも
`Other Color` になり、§4.2 どおりの自他同色に戻ります。**

### 黒の見え方は実機で確認してください（§10-1）

背景は中間グレー `(0.32, 0.33, 0.35)` です。黒い頂点との対比が足りるかは
実機で見ないと判断できません。§10-1 がまさにこの項目です。

見づらい場合の調整先
  * `BackgroundRoom` の `Surface Color` を明るくする
  * `Self Color` をグレー寄りにする

---

## 身長差のある人どうしで高さが合わないとき

相手の三角形の**高さの合わせ方**を選べます（`ExperimentSettings` の
`Vertical Alignment`）。

設定は 2 つに分かれています。体格正規化は §5.2、鉛直合わせは §5.3 の話で、
別の論点だからです。

| 設定 | 既定 | 意味 |
|---|---|---|
| **`Body Size Normalization`** | **`None`** | スケールを掛けない |
| `Vertical Alignment` | `VerticalShiftOnly` | 高さは身長差ぶんシフト |

**この組み合わせでは、A の三角形がそのままの形・大きさで提示され、
高さだけが身長差ぶん動きます。** 3 辺の長さは A のまま（合同）です。

スケールが 1 なので `VerticalShiftOnly` と `NeckHeight` は同じ結果になります。

### それぞれの選択肢

`Body Size Normalization`

| | 動作 |
|---|---|
| **`None`（既定）** | スケールなし。A の三角形がそのまま |
| `Apply` | s = L_B / L_A 倍（仕様書 §5.2 どおり） |

`Vertical Alignment`（`Apply` と組み合わせたときに効きます）

| | 首の高さ | 手の高さ |
|---|---|---|
| `VerticalShiftOnly` | 身長差ぶんシフト | 同じだけシフト（鉛直はスケールしない） |
| `NeckHeight` | 身長差ぶんシフト | スケールが掛かる |
| `FromBaselineFit` | 当てはめ任せ | 当てはめ任せ |

### なぜ当てはめだとずれるのか

**身長差そのものが原因ではありません。** 身長が違っても三角形が相似なら、
体格正規化の一様スケールで厳密に重なります。

問題は**形が相似にならない**ことです。

- 首頂点のオフセット d が全員 0.15 m 固定（§2.2）で、腕の長さだけが体格で変わる
- 腕の構え方が人によって違う

3 点最小二乗は残差を 3 頂点に配分するので、形の食い違いが**首の高さ**に出ます。
実測でも V0（首）の Y 差だけが系統的に出て、V1 / V2 はほぼ 0 でした。

### 首の高さで合わせる

```
translation.y = B の首の高さ − A の首の高さ
```

首頂点は頭部位置から決まる（`V0 = head − d·up`）ので、**この差がそのまま身長差**です
（d が打ち消し合います）。

- **腕の構え方に左右されません**（V0 は頭部位置だけで決まる）
- キャリブレーションの眼高が無い録画でも動きます
- 水平方向・ヨー・スケールには触れません。食い違いは手側へ移ります

記録に残ります。
```
# vertical_alignment: NeckHeight
# eye_height_A_m: 1.750000
# eye_height_B_m: 1.550000
```

### `None` は §5.2 を無効化します

体格正規化は「腕の短い被験者が、届かないせいで誤差が大きい」とならないための
補正です。切ると、**被験者は自分の腕では届かない位置を目標にすることがあります。**
体格が誤差に直接入り込みます。

体格比が 10% を超えてずれていると、Registration の確定時に Console へ警告が出ます。

```
[StimulusPresenter] 体格正規化を切った状態で体格差があります。
  L_A = 0.447 m, L_B = 0.331 m (比 0.741)
```

止めはしません。閾値はログを出すためだけのもので、解析上の判定には使いません（§6.3）。

**実測では体格比 0.741〜1.019 の幅がありました。** 届かないようなら、
刺激側の運動振幅を下げるのが筋です（`armSpan` / `handAmplitude`）。

記録に残ります。
```
# body_size_normalization: None
# vertical_alignment: VerticalShiftOnly
# characteristic_length_A_m / _B_m   ← 体格比はここから計算できます
```

---

## 中点と中点三角形（トライフォース）

各辺の中点を結ぶと、**上下反転・半分の大きさ**の三角形になります。
外側と重ねるとトライフォースの形です。反転も縮小も幾何の性質なので、
パラメータは持たせていません。

### 設定（`ExperimentSettings`）

| 項目 | 既定 |
|---|---|
| `Show Midpoints Self` / `Other` | **off** |
| `Show Medial Triangle Self` / `Other` | **off** |
| `Medial Line Style` | **`Dotted`**（`Solid` に変更可） |
| `Midpoint Sphere Diameter` | 0.02 m（頂点 0.03 より小さい） |
| `Medial Line Width` | 0.006 m（辺 0.01 より細い） |
| `Medial Dash Length` / `Gap Length` | 0.012 / 0.008 m |

中点の球と中点三角形は別々に、自分と相手も独立に切り替えられます。
変えたら **Play し直すだけ**で効きます。

線の引き方（点線 / 実線）は自他で分けていません。非対称の軸を増やさないためです。

### 中点三角形は C3 でのみ出ます

**仕様書 §4 は頂点と辺しか定義していません。** これは表示要素の追加です。

中点三角形は**辺とまったく同じ条件規則**に従います。設定を on にしても
**C1 / C2 では描かれません。**

| | C1 | C2 | C3 |
|---|---|---|---|
| 頂点球 | あり | あり | あり |
| 辺 | なし | なし | あり |
| **中点三角形（点線）** | **なし** | **なし** | 設定次第 |
| 中点の球 | 設定次第 | 設定次第 | 設定次第 |

線で結んだ時点で「三角形」という枠組みを与えてしまいます。C1 は頂点のみで
枠組みを与えないことが条件の定義で、C2 との差は教示だけでなければなりません（§0.2）。

実装では、条件が描画に影響する経路を**辺の有無ただ一つ**に絞ったままにしてあります。
そのため **C1 と C2 が同一になることは設定値に関わらず構造として保たれます**（テストで固定）。

> **中点の球は条件に依存しません。** 点であることは「頂点のみ」と矛盾しないので、
> 設定を on にすれば C1 / C2 でも出ます。これも消したい場合は言ってください。

使ったかどうかは記録に残ります。
```
# medial_display: midpoints_self/medial_self/Dotted
# medial_display: none
```

### 試行前には出ません

被験者番号の選択とキャリブレーションの間は中点も描きません。
教示より前に三角形の構造を見せないためで、辺を描かないのと同じ理由です。

---

## 自分の運動を録って刺激にする

合成刺激は既知の正弦波で、人の運動とは質が違います。自分で一度動いて録れば、
実際の運動で見え方を確認できます。**本番の刺激（take1-3）も同じ手順で撮影します。**

`Build Preview Scene` は 2 つのシーンを作ります。

| シーン | 用途 |
|---|---|
| `ExperimentDevicePreview.unity` | 追従課題 |
| `RecorderDevicePreview.unity` | **自分の運動を 16 秒で録る** |

### 手順

1. `RecorderDevicePreview.unity` を開いて Play
2. `Recorder Controller` の `Recording Id` を決める（例 `self1`）
3. 基準姿勢 → 確定キーで録画開始 → 区間の切れ目でトリガー
4. `ExperimentDevicePreview.unity` の `Stimulus Catalog` を変える
   * `Stimulus Id Source` を **`Explicit`**
   * `Stimulus Ids` に `self1` を入れる（3 本撮れば 3 つ並べる）
5. Play すると自分の運動が相手三角形として再生されます

> **演者と被験者が同じ人の録画を本番データに使ってはいけません。**
> 自分の運動を自分で追従すると、運動パターンを知っている分だけ追従が容易になります。
> 見え方の確認用です。

本番用は `RecorderDevice.unity`（93 秒・`recordings/` に保存）を使い、
`Recording Id` を `take1` / `take2` / `take3` にします。

---

## 見え方だけ確認したいとき（3 条件を 1 分で見る）

本番は 1 試行 93 秒 × 3 で約 5 分かかり、順序も割付（§5.5）で固定されるため
「C1 と C3 を見比べる」には向きません。短い試行の実機シーンを用意してあります。

### 準備（メニュー 1 つ）

**`Following Triangle > Device (Quest) > Build Preview Scene (short trials)`**

短い設定（1 試行 16 秒）と、それに合わせた刺激 `qt1/qt2/qt3` が同時に用意されます。

> 刺激は設定の区間長に合わせて作り直す必要があります。本番の刺激（93 秒）を
> 短い設定で再生すると、「区間2（並進のみ）」のつもりの時間帯に別の運動が
> 流れます。このメニューは設定と刺激をまとめて揃えます。

### 条件の ON/OFF と刺激の切り替え

場所は `My project/Assets/Experiment/Settings/ExperimentSettings.QuickTest.asset` です。
Project ウィンドウで `Assets > Experiment > Settings` を開き、クリックすると
Inspector に出ます。

| 項目 | 反映のタイミング |
|---|---|
| `Synthetic Stimulus Variant` | **Play し直すだけ**（シーンの作り直し不要） |
| `Use C1` / `Use C2` / `Use C3` | **Play し直すだけ** |

刺激 ID はシーンに焼き込まず設定から毎回導出します。焼き込むと
「切り替えたのに前のまま」になるためです。

Play 時にどの変種で走っているかが Console に出ます。

```
[StimulusCatalog] 見つかった刺激 3/3（変種 NarrowHands: qtn1 / qtn2 / qtn3）
```

刺激が無いときは実行すべきメニューまで出ます。

```
[StimulusCatalog] ... 不足: qtn1, qtn2, qtn3
Following Triangle > Device (Quest) > Build Preview Scene を実行すると生成されます。
```

**刺激の変種**

| 変種 | 両手の間隔 | 見開き | 区間 4 | 刺激 ID |
|---|---|---|---|---|
| `Default` | 0.80 m | 約 116 度 | 複合（両手） | `qt1` / `qt2` / `qt3` |
| `NarrowHands` | 0.40 m | 約 55 度 | 複合（両手） | `qtn1` / `qtn2` / `qtn3` |
| `NarrowHandsOneHand` | 0.40 m | 約 55 度 | **手のみ（右手だけ）** | `qtnh1` / `qtnh2` / `qtnh3` |

`NarrowHandsOneHand` は区間 3 と 4 の対比が「両手 対 片手」になり、
さらに **手の速度が他の変種の半分**です（手が速すぎるという報告への対応）。

| | 1 本目 | 2 本目 | 3 本目 |
|---|---|---|---|
| `Default` / `NarrowHands` | 0.35 Hz | 0.31 Hz | 0.27 Hz |
| `NarrowHandsOneHand` | **0.175 Hz** | **0.155 Hz** | **0.135 Hz** |

振幅は変えていないので可動範囲は同じで、速度だけ落ちます
（正弦波の最大速度は 2πfA なので周波数半分で速度半分）。頭部の運動は変えていません。
**§9 の暫定値であり、パイロットで確定する対象です。**

| 区間 | 運動 |
|---|---|
| 1 | 複合（両手） |
| 2 | 並進のみ |
| 3 | 手のみ（両手） |
| 4 | **手のみ（右手だけ）** |

> **区間 4 が §5.4 の定義（区間 1 と同じ「複合」）と違う運動になります。**
> この変種の記録は区間 4 を区間 1 と同じものとして扱えません。
> 区間を 5 つに増やさずここを差し替えたのは、区間数を変えると設定側の
> `segmentCount` と録画の長さが食い違い、再生スケジュールがずれるためです。

Quest 3 の水平視野は約 110 度なので、`Default` では**静止時点で両手が視野の端か外**に来ます。
2 頂点を同時に見るのが難しいのは幾何的な帰結です。

`Build Preview Scene` は**両方の変種を生成**します（ID が別なので上書きされません）。
1 回実行しておけば、以降は設定を変えて Play し直すだけで切り替わります。

> 既存の設定アセットでは、新しく追加した項目が `Default` のまま入っていることが
> あります（追加前に保存された項目は C# の初期値ではなく型の既定値になる）。
> 一度 Inspector で明示的に選んでください。

> `NarrowHands` は横に詰めた分を前に出しています（`armForward` 0.20 → 0.35 m）。
> 三角形がつぶれて §7.2 の退化に近づくのを避けるためです。
> **いずれも暫定値で、§9 のパイロットで確定する値です。**

### 条件を減らすと §5.5 の割付が崩れます

**2 次のグレコ・ラテン方格は存在しません**（直交するラテン方格の対が存在しない）。
そのため 2 条件では、条件順序と条件-刺激対応を 1 周期で同時に均衡させることが
**原理的にできません**。

| | 3 条件（仕様書どおり） | 2 条件 |
|---|---|---|
| 条件の提示順序 | 均衡する | 均衡する |
| 刺激の提示順序 | 均衡する | 均衡する |
| 条件-刺激の組 | **1 周期で均衡** | 6 名 1 周期で各組 2 回 |
| 被験者数 | **3 の倍数** | **6 の倍数** |

`Following Triangle > Print Counterbalance Table` が実際の出現回数の表を出します。
本番で条件を減らすなら、使う前に必ず確認してください。

記録には必ず残ります。
  `# enabled_conditions` / `# counterbalance_cycle_length` / `# follows_spec_counterbalance`

> **C2 を外すと §0.2 の中心的な問いが測れません。**
> C1 → C2 の差が「教示＝認知的枠組みの効果」であり、これが実験 1 の主目的です。
> 見え方の確認やパイロットでの時間短縮には問題ありません。

### 実行

`Assets/Experiment/Scenes/ExperimentDevicePreview.unity` を開いて **Play**
（Quest Link の場合）。

被験者 `PV01` の割付は、有効な条件を順に提示します
（3 条件なら **C1 → C2 → C3**）。実際の順序は `Build Preview Scene` の
Console 出力に出ます。

> 最初の画面で**人差し指トリガーを押さないでください**。番号が `PV02` に進み、
> 割付が C2 → C3 → C1 に変わります（§5.5 のラテン方格）。
> 決定は **A / X ボタン**です。
>
> 3 試行が終わると「すべての試行が終了しました」で止まります。
> もう一度見るには Play し直してください。

| | 見えるもの |
|---|---|
| 試行 1（C1） | 自分の 3 点 + 相手の 3 点。**辺なし** |
| 試行 2（C2） | **C1 と完全に同一の見え方**。教示文だけが違う |
| 試行 3（C3） | 上に加えて **自他それぞれに辺** |

### 両手にコントローラを持ってください

`Vertex Input Source = Controllers`（既定）では、**両手にコントローラを持った状態が
正しい姿勢**です。持ち替えは不要で、そのままボタンも押せます。

| コントローラ | 動作 |
|---|---|
| **A / X** | 決定 |
| 人差し指トリガー | 選択を進める / 区間マーカー |
| **B / Y** | 中断 |

片方でも接続が切れる・置いたままで追跡が止まると三角形は出ません
（§7.1 の方針で、欠損フレームは補間せず無効にしています）。
その場合 HUD が**どちらのコントローラか**を名指しします。

### Quest Link で行ってください

刺激は `Application.persistentDataPath/recordings-quicktest/` から読まれます。

- **Quest Link**：アプリは PC 上の Unity で動くので、生成した刺激がそのまま使われます
- **APK**：端末側のパスになるため、刺激が見つからず
  「刺激を読み込めません」で停止します。APK で見たい場合は 3 ファイルを押し込みます

```
adb push <PCのrecordings-quicktestの3ファイル> \
  /sdcard/Android/data/<パッケージ名>/files/recordings-quicktest/
```

PC 側のパスは `Following Triangle > Quick Test > Open Quick Test Logs Folder` の
隣のフォルダ（`recordings-quicktest`）です。

### 本番データには使えません

- 刺激が**合成録画**（既知の正弦波運動、`performerId = SYNTHETIC`）
- 区間長が本番と違う（3 秒 / 本番 20 秒）
- ログは `logs-quicktest/`、被験者 ID は `PV01`（本番のプロファイルを汚しません）

---

# A. エディタだけで通す（約 1 分・HMD 不要）

### 準備（1 回）

**`Following Triangle > Quick Test > Set Up Quick Test`**

短縮設定（1 試行 16 秒）、合成刺激 3 本、専用シーンが一度に用意されます。
本番の設定・シーン・データには一切触れません。

### 実行

`Assets/Experiment/Scenes/ExperimentQuickTest.unity` を開いて **Play**。

| キー | 動作 |
|---|---|
| **Space** | 決定・次へ |
| **M** | 選択を進める |
| **Esc** | 中断 |

1. 被験者番号（`QT01`）→ **Space**
2. `Mock Vertex Source` の `Animate` を **off** にして 2 秒静止（キャリブレーション）
3. **Space** → 教示が出る → **Space**
4. 基準姿勢 2 秒（相手三角形は出ません）
5. 追従 14 秒。`Animate` を **on** にすると自己三角形が動きます
6. **Space** → 試行 2 → 試行 3 → 終了

### 結果

**`Following Triangle > Quick Test > Open Quick Test Logs Folder`** → CSV が 6 本

後片付けは **`Quick Test > Delete Quick Test Data`**。

詳細：`docs/quick_test.md`

---

# B. Quest Link（Play ボタンで実機実行）

### 準備

Unity 側は **済んでいます**（Standalone の OpenXR ローダーは有効）。
状態確認は **`Device (Quest) > Verify Quest Link Setup`**。

PC 側（手動・初回のみ）：

1. **Meta Quest Link** を起動
2. `設定 > 一般 > OpenXR ランタイム` を **「Meta Quest Link」**
3. `設定 > ベータ > 開発者ランタイム機能` を有効化
   → さらに **「Link 経由のハンドトラッキング」** を有効化
4. Link ケーブルで接続し、ヘッドセット内で **Link を開始**

> 手順 3 を忘れると手の骨格が取れず V1/V2 が欠落します。
> 頭は動くのに三角形の手の頂点が出ない、という症状になります。

### 実行

`Assets/Experiment/Scenes/ExperimentDevice.unity` を開いて **Play**。

記録モードは `RecorderDevice.unity`。

| コントローラ | 動作 |
|---|---|
| **A / X** | 決定 |
| 人差し指トリガー | 選択を進める / 区間マーカー |
| **B / Y** | 中断 |

> **コントローラは実験者が持ってください。**
> 被験者・演者の手はハンドトラッキングで頂点を取るため、
> 本人が握ると骨格が取得できません。

### Link では測定値を取らないこと

- リフレッシュレートは PC 側の設定に従い、90 Hz にならない場合があります（§1）
- 遅延が APK 版より大きく、**追従精度の値は本番と比較できません**

Link は「動くこと・見え方・トラッキング範囲」の確認に使ってください。

---

# C. APK ビルド（本番）

### C-1. ビルドターゲットを Android に

`File > Build Profiles` → **Android** → `Switch Platform`（初回は数分）

### C-2. XR Plug-in Management（初回のみ）

`Edit > Project Settings > XR Plug-in Management` → **Android タブ** → **OpenXR** にチェック

### C-3. 実機用シーンの生成

**`Following Triangle > Device (Quest) > Build Device Scenes`**

（既に生成済みですが、設定を変えたら作り直してください）

### C-4. Quest 側の準備（初回のみ）

1. スマホの **Meta Horizon アプリ**で開発者モードを有効化
2. USB 接続 → ヘッドセット内で「USB デバッグを許可」
3. `adb devices` で `device` と出ることを確認

### C-5. ビルド

`File > Build Profiles` → **Android** → **`Build And Run`**

詳細：`docs/device_setup.md`

---

## 本番の実験を始める前に

### 刺激を撮り直してください

現在ある刺激は **合成録画**（`performerId = SYNTHETIC`）です。
既知の正弦波運動で、§8.2 の検証用に生成したものです。
**本番データには使えません。**

実機の記録モード（`RecorderDevice.unity`）で演者 A を 3 本撮り、
`Recording Id` を `take1` / `take2` / `take3` にしてください。

### チェックリスト

- [ ] `Verify Quest Configuration` が全 OK
- [ ] 刺激 3 本を実機で撮影済み（合成でない）
- [ ] `Following Triangle > Print Counterbalance Table` で割付表を印刷
- [ ] 被験者数を **3 の倍数**で計画（グレコ・ラテン方格の周期）
- [ ] `ExperimentSettings` の `Segment Seconds` が 20
- [ ] 教示文（`Assets/StreamingAssets/instructions.json`）の文言を確認

### 実機で最初に見ること

1. **90 Hz が適用されているか** — Console の `[XrRuntimeConfig]` のログ
2. **V0 が頭部回転に追従しないこと** — **ピッチ（うなずき）で確認**。
   ヨーだけでは実装が誤っていても差が出ません
3. **ハンドトラッキングの実効範囲** — パイロットの主目的（§7.1, §9）
4. **文字サイズ・頂点球の視認性** — `docs/device_setup.md` §7-4, §7-5

---

## 現在の状態（2026-10-13 時点で確認済み）

| 項目 | 状態 |
|---|---|
| 日本語フォント | 生成済み |
| 実機シーン（`ExperimentDevice` / `RecorderDevice`） | 生成済み・OVR 配線済み |
| Quest Link 用 Standalone OpenXR ローダー | 有効 |
| ビルドターゲット | Android |
| `handTrackingSupport` | `ControllersAndHands` |
| **AndroidManifest のハンドトラッキング許可** | **無し** |
| 刺激 | 合成のみ（本番には使えない） |

太字の 1 つは `Configure Project For Quest` を実行し直すと解決します。
設定は入っていますが manifest が古い状態です（manifest 再生成を足す前に
実行されたため）。Link では症状が出ませんが、APK では手が取れません。

---

## ドキュメントの地図

| ファイル | 内容 |
|---|---|
| `how_to_run.md` | この文書。実行方法の入口 |
| `stage6_verification.md` | 合成刺激の生成とパイプラインの自己検査 |
| `quick_test.md` | A（エディタだけ）の詳細 |
| `device_setup.md` | B・C（実機）の詳細 |
| `platform_notes.md` | Unity / SDK のバージョンと非推奨 API |
| `stage1`〜`stage6_verification.md` | 各段階の実装内容と検証手順 |
| `experiment1_spec.md` | 仕様書 |
