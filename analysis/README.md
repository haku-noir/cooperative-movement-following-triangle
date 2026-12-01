# 解析スクリプト

このページは、旧実装（`My project/`）の試行 CSV を読む `analyze_trials.py` の説明です。
`FullBodyFollow/`（PC VR ＋ REBOCAP）の追従ログの解析は `analyze_fullbody.py` で、説明は [`README_fullbody.md`](README_fullbody.md) にあります。
`FullBodyFollow/` の、姿勢の移行の再生で行った試行のログの解析は `analyze_transitions.py` で、説明は [`README_transitions.md`](README_transitions.md) にあります。

試行 CSV を読んで、表と図を出します。

```
pip install matplotlib
python analysis/analyze_trials.py                      # 動作テストのログ
python analysis/analyze_trials.py --logs <dir>         # 保存先を指定
python analysis/analyze_trials.py --timeseries all     # 全試行の時間推移
python analysis/analyze_trials.py --dark               # 暗い背景の図
python analysis/analyze_trials.py --trial list         # 試行の一覧を見る
python analysis/analyze_trials.py --trial 181628       # その試行を頂点ごとに詳しく
```

出力は `analysis/out/` に入ります。

## 方針：閾値判定を入れない（仕様書 §6.3）

出すのは**記述統計だけ**です。「一致した / しなかった」の二値化は含みません。
閾値を決めるのは解析者であり、このスクリプトは何通りでも試せるよう
生の平均と分布を出すところまでを担います。

同じ理由で、**品質の悪い試行を自動で除外しません**。Registration 残差や
再センタリングの有無は表に出しますが、落とすかどうかは解析者が決めます。

## 出力

| ファイル | 内容 |
|---|---|
| `summary_trials.csv` | 1 試行 1 行。設定・品質指標・誤差の要約 |
| `summary_segments.csv` | 1 (試行 × 区間) 1 行 |
| `fig1_error_by_segment.png` | 条件 × 区間の平均誤差 |
| `fig2_error_timeseries.png` | 誤差の時間推移（既定は直近セッション） |
| `fig3_registration_vs_error.png` | Registration 残差と誤差の関係 |
| `fig4_error_by_vertex.png` | 頂点ごとの誤差（首 / 左手 / 右手） |
| `fig5_<試行名>_vertices.png` | **指定した試行の、頂点ごとの誤差の時間推移** |
| `trial_<試行名>_stats.csv` | **指定した試行の平均・分散・標準偏差** |

図と同じ数字が必ず表にも出ます。図だけが読める形にはしていません。

## 試行を 1 本選んで詳しく見る

`--trial` にファイル名の一部を渡します（`--trial list` で一覧）。

**`fig5`** は 3 頂点（首 V0 / 左手 V1 / 右手 V2）の誤差を重ねて描きます。
同じ時刻にどの頂点が誤差を担っているかを比べたいので、上下に分けず重ねています。
単位は m（正規化しない）。3 頂点は同じ単位・同じスケールなので直接比較できます。

**統計**は範囲ごとに平均・分散・標準偏差・最小・最大を出します。

| 範囲 | 意味 |
|---|---|
| `whole_logged` | 記録された全期間（導入区間を含む） |
| `analysed_segments` | 区間 1〜4 のみ（導入を除く） |
| `segment_1`〜`segment_4` | 区間ごと |

指標は `dist_V0` / `dist_V1` / `dist_V2`（各頂点, m）、`dist_sum`（3 頂点の合計, m）、
`dist_sum_norm`（合計 ÷ 体格 L, 無次元）です。

**分散は母分散**（その試行そのものの散らばり）で、標本分散ではありません。
標準偏差も併記しています。単位が m のままで読めるためです。

## 交絡の自動検出

集計を出すだけだと「C1 より C3 が小さい」と読まれてしまいます。
交絡が残っているかはログのヘッダに書いてあるので、該当すれば必ず警告します。

- 被験者が 1 名しかいない
- 仕様書 §5.5 の割付ではない（`follows_spec_counterbalance = 0`）
- 条件ごとに違う刺激が使われている（条件と刺激の交絡）
- 自他を色で区別している（§0.3 のスコープ外。§4.2 は自他同色を求めている）
- 手の頂点の入力源が混在している（頂点の定義が違う）
- Registration 残差が試行間で開いている
- 同一被験者で誤差が時間順に減っている（練習効果）

## Registration 残差について

**残差は追従誤差の下限を決めます。** 基準姿勢がうまく静止できないと
A の基準三角形が B の基準姿勢に重ならず、どれだけ上手に追従しても
誤差が大きく出ます。`fig3` がその関係を示します。

残差はヘッダ（`registration_residual_rms_m`）に毎回残るので、
後処理で残差の大きい試行を除外する判断ができます。

## 図の文字が英語な理由

matplotlib の既定フォントは日本語グリフを持たないので、日本語を入れると
豆腐（□）になります。環境ごとに CJK フォントを探す作りは壊れやすいため、
図の中は英語に統一し、日本語は端末に出す表の側に置いています。

## 配色

色覚特性に対する安全性を検証済みのパレットを、規定の並び順のまま使っています。
並び順自体が安全性の仕組みなので、見た目の好みで入れ替えないでください。
系列が増えても 9 色目を作らず、まとめるか図を分けます。

散布図のように全組み合わせが隣り合う図は 3 系列までです（条件は最大 3 つなので
現状は収まっています）。
