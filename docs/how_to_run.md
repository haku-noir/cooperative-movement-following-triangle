# 実行方法（入口）

最終更新：2026-10-05

実行の仕方は 3 通りあります。目的で選んでください。

| | 方法 | 所要 | HMD | 用途 |
|---|---|---|---|---|
| **A** | エディタだけ | 約 1 分 | 不要 | フローが通るかの確認 |
| **B** | Quest Link（Play ボタン） | 数秒で起動 | 必要（PC 接続） | 見え方・トラッキング範囲の確認、パイロット |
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

## 現在の状態（2026-10-05 時点で確認済み）

| 項目 | 状態 |
|---|---|
| 日本語フォント | 生成済み |
| 実機シーン（`ExperimentDevice` / `RecorderDevice`） | 生成済み・OVR 配線済み |
| Quest Link 用 Standalone OpenXR ローダー | 有効 |
| **`handTrackingSupport`** | **`ControllersOnly`（未設定）** |
| **AndroidManifest のハンドトラッキング許可** | **無し** |
| 刺激 | 合成のみ（本番には使えない） |

太字の 2 つは `Configure Project For Quest` で解決します。

---

## ドキュメントの地図

| ファイル | 内容 |
|---|---|
| `how_to_run.md` | この文書。実行方法の入口 |
| `quick_test.md` | A（エディタだけ）の詳細 |
| `device_setup.md` | B・C（実機）の詳細 |
| `platform_notes.md` | Unity / SDK のバージョンと非推奨 API |
| `stage1`〜`stage6_verification.md` | 各段階の実装内容と検証手順 |
| `experiment1_spec.md` | 仕様書 |
