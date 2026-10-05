# Meta Quest 実機で実行する手順

エディタでの動作確認（`docs/quick_test.md`）が済んでいることを前提とします。

実機で動かす方法は 2 通りあります。

| | Quest Link（§A） | APK ビルド（§B） |
|---|---|---|
| 起動 | **Unity の Play ボタン** | ビルド → 転送 |
| 1 回あたり | 数秒 | 数分 |
| 用途 | 開発・確認・パイロット | 本番の実験 |
| PC 接続 | 必要（有線推奨） | 不要 |

**確認作業は Quest Link が圧倒的に速い**ので、まずそちらを設定することを勧めます。
本番の実験では PC に繋がれていない APK 版を使ってください。

---

# A. Quest Link（Play ボタンで実機実行）

## A-1. Unity 側（メニュー 1 つ）

**`Following Triangle > Device (Quest) > Enable Play Mode Over Quest Link`**

Standalone 用の OpenXR ローダーを有効にします。
**`Verify Quest Link Setup`** でいつでも状態を確認できます。

> ### なぜ Standalone なのか
>
> Unity のエディタ Play モードは、**アクティブなビルドターゲットに関係なく
> 必ず Standalone の XR 設定を使います。**
> （`XRGeneralSettingsPerBuildTarget.PlayModeStateChanged` が
> `SettingsForBuildTarget(BuildTargetGroup.Standalone)` を読んでいる）
>
> したがって **ビルドターゲットは Android のままで構いません。**
> 逆に、実機ビルド用に Android だけ設定していると Standalone 側が空のままになり、
> Play を押しても何も起きません。

## A-2. PC 側（手動）

1. **Meta Quest Link**（PC アプリ）をインストールして起動
2. `設定 > 一般 > OpenXR ランタイム` を **「Meta Quest Link」** に設定
3. `設定 > ベータ > 開発者ランタイム機能` を有効化
   さらに **「Link 経由のハンドトラッキング」** を有効化
4. Quest を Link ケーブルで接続し、ヘッドセット内で **Link を開始**

> **手順 3 を忘れると手の骨格が取れず V1/V2 が欠落します（§2.3）。**
> 頭は動くのに三角形の手の頂点が出ない、という症状になります。
>
> Air Link でも動きますが遅延が増えるため、計測には有線を推奨します。

## A-3. 実行

`Assets/Experiment/Scenes/ExperimentDevice.unity` を開いて **Play**。

記録モードを試す場合は `RecorderDevice.unity`、
モード選択から入る場合は `Boot.unity` を開いてください。

## A-4. Link 実行時の注意

- **リフレッシュレートは Link 経由だと PC 側の設定に従います。**
  90 Hz が適用されない場合があり、`XrRuntimeConfig` がエラーを出します。
  §1 の要求を満たすかは APK 版で確認してください。
- 遅延が APK 版より大きいため、**追従精度の値そのものは本番と比較できません。**
  Link は「動くこと・見え方・トラッキング範囲」の確認に使ってください。

---

# B. APK ビルド（本番用）

## 0. 全体の流れ

| | 作業 | 自動化 |
|---|---|---|
| 1 | Quest 側の開発者設定 | 手動（あなた） |
| 2 | プロジェクト設定を Quest 向けにする | **メニュー 1 つ** |
| 3 | ビルドターゲットを Android に切替 | 手動（Unity の仕様上、自動化しない） |
| 4 | XR Plug-in Management で OpenXR 有効化 | 手動（プラットフォーム切替後） |
| 5 | 実機用シーンの生成 | **メニュー 1 つ** |
| 6 | APK をビルドして転送 | 手動 |

---

## 1. Quest 側の準備（初回のみ）

1. スマートフォンの **Meta Horizon アプリ** で対象の Quest を選び、
   **開発者モード**を有効にする（Meta の開発者アカウント登録が必要）
2. Quest を USB で PC に接続
3. Quest を装着し、表示される **「USB デバッグを許可しますか」** を許可

確認：

```
adb devices
```

`device` と表示されればつながっています。`unauthorized` なら手順 3 をやり直してください。

> `adb` は Unity の Android モジュールに同梱されています。
> `C:\Program Files\Unity\Hub\Editor\6000.3.24f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe`

---

## 2. プロジェクト設定（メニュー 1 つ）

**`Following Triangle > Device (Quest) > Configure Project For Quest`**

以下がまとめて適用され、結果が Console に検証付きで出ます。

| 設定 | 値 | 根拠 |
|---|---|---|
| Hand Tracking Support | `ControllersAndHands` | 仕様書 §1 |
| AndroidManifest.xml | ハンドトラッキングの feature / permission を付与 | 仕様書 §2.3 |
| Android アーキテクチャ | ARM64 | Quest の要件 |
| スクリプティングバックエンド | IL2CPP | 同上 |
| minSdkVersion | 32 | Horizon OS の要件 |
| Color Space | Linear | Quest 向け推奨 |

> **Hand Tracking Support がいちばん重要です。**
> `ControllersOnly` のままだと `OVRSkeleton` が骨格データを返さず、
> **V1/V2（両手の頂点）が取れません。** しかもエディタ上のモック検証では
> この問題が一切現れないため、実機で初めて発覚します。

> **AndroidManifest.xml も同時に更新されます。**
> プロジェクト設定を変えただけでは manifest に
> `oculus.software.handtracking` と `com.oculus.permission.HAND_TRACKING` が
> 入らず、**ビルドした APK でだけ手が取れません。**
>
> さらにやっかいなのは、Quest Link 経由では PC 側のランタイムが権限を扱うため、
> **Link で試しているあいだはこの不備が一切症状として現れない**ことです。
> Link で動いたから大丈夫、とは言えません。

いつでも **`Verify Quest Configuration`** で現在の状態を確認できます。
manifest の実内容も確認するので、設定だけ直して manifest が古いままの状態を検出できます。

---

## 3. ビルドターゲットを Android に切替（手動）

`File > Build Profiles` → **Android** → `Switch Platform`

初回は全アセットの再インポートが走るため数分かかります。

> これは自動化していません。プラットフォーム切替はプロジェクト全体の
> 再インポートを伴う重い操作で、意図せず走ると作業中の状態を壊すためです。

---

## 4. XR Plug-in Management（手動・初回のみ）

`Edit > Project Settings > XR Plug-in Management` → **Android タブ** → **OpenXR** にチェック

続いて `XR Plug-in Management > OpenXR` → **Android タブ** で、

- `Interaction Profiles` に **Oculus Touch Controller Profile** が入っていること
- `OpenXR Feature Groups` の **Meta Quest** が有効であること

を確認します（Meta XR SDK が自動で入れている場合が多いです）。

`Verify Quest Configuration` で `§1 OpenXR ローダー資産` が OK になれば完了です。

---

## 5. 実機用シーンの生成（メニュー 1 つ）

**`Following Triangle > Device (Quest) > Build Device Scenes`**

以下の 2 シーンが生成され、Build Settings に登録されます。

```
Assets/Experiment/Scenes/ExperimentDevice.unity
Assets/Experiment/Scenes/RecorderDevice.unity
```

### エディタ用シーンとの違いは 2 箇所だけ

| | エディタ | 実機 |
|---|---|---|
| 頂点供給元 | `MockVertexSource` | `OvrVertexSource` |
| 入力 | `KeyboardRecorderInput` | `OvrRecorderInput` |

これに `OVRCameraRig` と `XrRuntimeConfig` が加わります。
**`ExperimentDriver` 以下のロジックはエディタとまったく同じものが走ります。**

### 自動で行われる設定

- `OVRManager` のトラッキング原点を **Floor Level** に（仕様書 §1）
  眼高 h の計測（§5.1-1）が CenterEye のワールド Y に依存するため必須
- 両手に `OVRHandPrefab` を配置し、Hand / Skeleton / Mesh の種別を左右それぞれに設定
- `XrRuntimeConfig` を `ExperimentDriver` の再センタリング監視と
  ランタイム情報の両方に配線（§1, §6.2）
- **手のメッシュ描画を無効化**（次節）

### 手は描画しません

仕様書 §4 が提示すると定めているのは頂点球と（C3 では）辺、そして背景だけです。
手が見えていると、三角形を介さずに相手の手と自分の手を直接見比べられてしまい、
**三角形提示の効果を測るという実験の目的が成立しません。**

骨格データ（`OVRSkeleton` / `OVRHand`）は必要なので、描画だけを止めています
（`SkinnedMeshRenderer` / `OVRMeshRenderer` / `OVRSkeletonRenderer` を無効化）。

> これは仕様書に明示されていない判断です。手を見せる運用にしたい場合は
> ご指示ください。

---

## 6. ビルドと転送

`File > Build Profiles` → **Android** → `Build And Run`

Quest がつながっていれば、ビルド後に自動でインストールされ起動します。

APK だけ作る場合は `Build` を選び、あとから：

```
adb install -r <出力した.apk>
```

### 起動後

`Boot` シーンのモード選択が出ます（§3）。コントローラで操作します。

| ボタン | 動作 |
|---|---|
| **A / X** | 決定 |
| 人差し指トリガー | 選択を進める / 区間マーカー |
| **B / Y** | 中断 |

> **コントローラは実験者が持ってください。**
> 被験者 B と演者 A の手はハンドトラッキングで頂点を取る（§2.3）ため、
> 本人がコントローラを握ると骨格が取得できなくなります。

---

## 7. 実機で最初に確認すること

### 7-1. 90 Hz が適用されているか（§1）

起動直後の Console（`adb logcat` または Unity の Device Console）に
`XrRuntimeConfig` のログが出ます。

```
[XrRuntimeConfig] リフレッシュレート 90 Hz を適用しました。
```

適用できなかった場合はエラーとして出て、利用可能な値も併記されます。
実効値は CSV ヘッダの `# display_frequency_effective_hz` にも残ります。

### 7-2. V0 が頭部回転に追従しないこと（§2.2）

**ピッチ方向（うなずき）で確認してください。**
ヨー（左右を見回す）だけでは、実装が誤っていても差が出ません。
重力方向はヨー回転の不動軸だからです。

うなずいたときに首の球が前後に動いたら、実装が §2.2 に違反しています。

### 7-3. ハンドトラッキングの実効範囲（§7.1, §9）

これがパイロットの主目的です。記録モードで演者 A を撮りながら、
`hand_L_conf` / `hand_R_conf` が High を保てる運動範囲を測ってください。

記録モードには**低信頼になったら演者に警告する機能**があるので、
収録中にその場で気づけます。

### 7-4. 文字サイズ

HUD と教示文の大きさは **視角（度）** で指定します。world 単位ではなく視角にしているのは、
読みやすさが網膜像の大きさで決まるためです。提示距離を変えても見た目が変わりません。

`RecorderHud` コンポーネントの項目：

| 項目 | 既定 | 意味 |
|---|---|---|
| `Line Height Degrees` | 2.4 | 1 行の高さ。1.5 m 先で約 6.3 cm、文字そのものは約 1.6 度 |
| `Panel Width Degrees` | 30 | 折り返し幅。日本語で 1 行あたり約 19 文字 |
| `Distance Meters` | 1.5 | 頭部からの距離。サイズ計算にも使う |

**Play を止めずに調整できます。** インスペクタで値を変えるとその場で反映されます。
Quest Link なら、かぶったまま値を動かして決められます。

目安：

- 2.4 度 → Quest 3 で漢字 1 文字あたり約 40 px。画数の多い漢字も読める
- 1.5 度 → 約 25 px。読めるが「験」「観」のような画数の多い字は潰れ始める
- 1.0 度以下 → 日本語には小さすぎる

> fontSize を直接指定する項目は意図的に無くしてあります。
> TMP の fontSize は world 単位に紐づくため、距離を変えた瞬間に見た目が崩れ、
> 「被験者に何度の大きさで見せたか」も言えなくなります。

### 7-5. 頂点球の大きさと視認性（§10-1）

| 項目 | 既定 | 根拠 |
|---|---|---|
| `Vertex Sphere Diameter` | 0.03 m | 仕様書 §4.1（パイロットで確定, §9） |
| `Edge Line Width` | 0.01 m | 仕様書 §4.3（同上） |

自己三角形の頂点は眼から 0.3〜0.5 m にあるので、直径 3 cm は視角 3〜6 度に相当します。
大きすぎる／小さすぎると感じたら `ExperimentSettings` で変更してください。
**自己と相手で同じ値が使われます**（§4.2）。片方だけ変える経路はありません。

背景グリッドに埋もれないか、明るすぎないかは `Vertex Color` / `Edge Color` で調整します。

現在はシェーダを **Unlit** にしてあります（照明由来の陰影が奥行き手がかりとして
混入するのを避けるため）。その結果として球は平坦に見えます。

---

## 8. データの取り出し

Quest 上の保存先：

```
/sdcard/Android/data/<パッケージ名>/files/
  recordings/    録画 JSON
  profiles/      被験者プロファイル
  logs/          試行 CSV
```

```
adb pull /sdcard/Android/data/<パッケージ名>/files/logs ./logs
adb pull /sdcard/Android/data/<パッケージ名>/files/recordings ./recordings
```

パッケージ名は `Project Settings > Player > Identification > Package Name` です。

### 教示文の差し替え（§7.4）

同じ場所の `instructions.json` を取り出して編集し、押し戻せば反映されます。
再ビルドは不要です。

```
adb pull /sdcard/Android/data/<パッケージ名>/files/instructions.json
adb push instructions.json /sdcard/Android/data/<パッケージ名>/files/
```

---

## 9. 実機に持っていく前のチェックリスト

- [ ] `Verify Quest Configuration` がすべて OK
      （AndroidManifest のハンドトラッキング許可も含む。Link で動いても APK で
      動くとは限らない）
- [ ] `Build Device Scenes` を実行済み
- [ ] 刺激 3 本（`take1` / `take2` / `take3`）を**実機の記録モードで**撮影済み
      （合成刺激は `performerId = SYNTHETIC`。本番には使わない）
- [ ] `Print Counterbalance Table` で割付表を印刷
- [ ] 被験者数を 3 の倍数で計画
- [ ] `ExperimentSettings` の `Segment Seconds` が 20 に戻っている
      （動作テストで変更した場合。専用アセットを使っていれば影響なし）
