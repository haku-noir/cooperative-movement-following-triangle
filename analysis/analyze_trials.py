"""試行 CSV を集計して表と図を出す。

使い方
    python analysis/analyze_trials.py                 # 動作テストのログを見る
    python analysis/analyze_trials.py --logs <dir>     # 保存先を指定する
    python analysis/analyze_trials.py --dark           # 暗い背景の図を出す

方針（仕様書 §6.3）
    **閾値判定も二値化も入れない。** ここが出すのは記述統計だけで、
    「一致した / しなかった」の判断は含まない。閾値を決めるのは解析者であり、
    このスクリプトは何通りでも試せるように生の平均と分布を出すところまでを担う。

    同じ理由で、品質の悪い試行を自動で除外しない。Registration 残差や
    再センタリングの有無は表に出すが、落とすかどうかは解析者が決める。

図の文字を英語にしている理由
    matplotlib の既定フォントは日本語グリフを持たないので、日本語を入れると
    豆腐（□）になる。環境ごとに CJK フォントを探す作りは壊れやすいため、
    図の中は英語に統一し、日本語は端末に出す表の側に置いている。
"""

from __future__ import annotations

import argparse
import csv
import io
import math
import os
import statistics as st
import sys
from collections import defaultdict

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402  (Agg を選んだ後に import する)

# ---------------------------------------------------------------------------
# 配色
#
# カテゴリ系の並び順は色覚特性に対する安全性のための固定順であり、見た目の
# 好みで入れ替えてはいけない。系列が増えても 9 色目を作らず、まとめるか
# 図を分ける。
# ---------------------------------------------------------------------------

LIGHT = {
    "surface": "#fcfcfb",
    "ink": "#0b0b0b",
    "ink2": "#52514e",
    "muted": "#898781",
    "grid": "#e1e0d9",
    "axis": "#c3c2b7",
    "series": ["#2a78d6", "#eb6834", "#1baf7a", "#eda100"],
}

DARK = {
    "surface": "#1a1a19",
    "ink": "#f0efec",
    "ink2": "#c3c2b7",
    "muted": "#898781",
    "grid": "#2c2c2a",
    "axis": "#383835",
    "series": ["#3987e5", "#d95926", "#199e70", "#c98500"],
}

SEGMENTS = ["segment_1", "segment_2", "segment_3", "segment_4"]

# 区間が何を測るためのものかを図に出す（仕様書 §5.4）。
SEGMENT_LABELS = {
    "segment_1": "1\ncombined",
    "segment_2": "2\ntranslation",
    "segment_3": "3\nhands",
    "segment_4": "4\ncombined",
}


# ---------------------------------------------------------------------------
# 読み込み
# ---------------------------------------------------------------------------


class Trial:
    """1 試行ぶんの CSV。"""

    def __init__(self, path: str):
        self.path = path
        self.name = os.path.basename(path)[:-4]
        self.header: dict[str, str] = {}
        self.rows: list[dict[str, str]] = []

        with io.open(path, encoding="utf-8") as handle:
            data_lines = []
            for line in handle:
                if line.startswith("#"):
                    if ":" in line:
                        key, value = line[1:].split(":", 1)
                        self.header[key.strip()] = value.strip()
                else:
                    data_lines.append(line)

        self.rows = list(csv.DictReader(data_lines))

    # -- ヘッダから引く値 --------------------------------------------------

    def text(self, key: str, default: str = "") -> str:
        return self.header.get(key, default)

    def number(self, key: str) -> float:
        try:
            return float(self.header[key])
        except (KeyError, ValueError):
            return float("nan")

    @property
    def participant(self) -> str:
        return self.text("participant_id", "?")

    @property
    def condition(self) -> str:
        return self.text("condition", "?")

    @property
    def stimulus(self) -> str:
        return self.text("stimulus_id", "?")

    @property
    def trial_index(self) -> str:
        return self.text("trial_index", "?")

    @property
    def recorded_at(self) -> str:
        return self.text("recorded_at", "")

    # -- 行から計算する値 --------------------------------------------------

    def values(self, column: str, segment: str | None = None) -> list[float]:
        out = []
        for row in self.rows:
            phase = row.get("phase_marker", "")
            if segment is None:
                if not phase.startswith("segment"):
                    continue
            elif phase != segment:
                continue

            try:
                value = float(row[column])
            except (KeyError, ValueError):
                continue

            if not math.isnan(value):
                out.append(value)

        return out

    def series(self, column: str) -> tuple[list[float], list[float]]:
        """解析対象区間の (時刻, 値)。時刻は試行開始からの秒。"""
        times, vals = [], []
        if not self.rows:
            return times, vals

        t0 = float(self.rows[0]["t"])
        for row in self.rows:
            try:
                value = float(row[column])
            except (KeyError, ValueError):
                continue
            times.append(float(row["t"]) - t0)
            vals.append(value)

        return times, vals

    def segment_bounds(self) -> list[tuple[str, float, float]]:
        """phase_marker の切れ目から区間の時間範囲を作る。"""
        if not self.rows:
            return []

        t0 = float(self.rows[0]["t"])
        spans: dict[str, list[float]] = {}
        for row in self.rows:
            phase = row.get("phase_marker", "")
            t = float(row["t"]) - t0
            if phase not in spans:
                spans[phase] = [t, t]
            else:
                spans[phase][1] = t

        order = ["baseline", "lead_in"] + SEGMENTS
        return [(p, spans[p][0], spans[p][1]) for p in order if p in spans]

    # -- 品質 --------------------------------------------------------------

    def recenter_count(self) -> int:
        return sum(1 for r in self.rows if r.get("recenter_flag") in ("1", "true", "True"))

    def tracking_loss_count(self) -> int:
        lost = 0
        for row in self.rows:
            left = row.get("hand_L_tracked") in ("1", "true", "True")
            right = row.get("hand_R_tracked") in ("1", "true", "True")
            if not (left and right):
                lost += 1
        return lost

    def degenerate_count(self) -> int:
        """Procrustes の回転が定義できなかったフレーム数（§7.2 の退化）。"""
        return sum(1 for r in self.rows if r.get("proc_rot_defined") in ("0", "false", "False"))


def load_trials(logs_dir: str) -> list[Trial]:
    if not os.path.isdir(logs_dir):
        sys.exit(f"ログフォルダが見つかりません: {logs_dir}")

    paths = []
    for name in sorted(os.listdir(logs_dir)):
        if not name.endswith(".csv"):
            continue
        if "_registration" in name:
            continue
        paths.append(os.path.join(logs_dir, name))

    trials = []
    for path in paths:
        trial = Trial(path)
        if trial.text("log_kind") != "trial":
            continue
        if not trial.values("dist_sum_norm"):
            print(f"  [skip] 解析対象区間のデータがありません: {trial.name}")
            continue
        trials.append(trial)

    trials.sort(key=lambda t: t.recorded_at)
    return trials


# ---------------------------------------------------------------------------
# 表
# ---------------------------------------------------------------------------


def mean(values: list[float]) -> float:
    return st.mean(values) if values else float("nan")


def write_tables(trials: list[Trial], out_dir: str) -> None:
    """図と同じ数字を表でも出す。図だけが読める形にしない。"""

    per_trial = os.path.join(out_dir, "summary_trials.csv")
    with io.open(per_trial, "w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow([
            "file", "recorded_at", "participant_id", "trial_index", "condition",
            "stimulus_id", "vertex_input_source", "enabled_conditions",
            "follows_spec_counterbalance", "distinguish_self_and_other_by_color",
            "registration_residual_rms_m", "characteristic_length_B_m",
            "body_scale_factor", "frames_analysed",
            "dist_sum_norm_mean", "dist_sum_norm_median", "dist_sum_norm_sd",
            "dist_V0_mean", "dist_V1_mean", "dist_V2_mean",
            "proc_residual_norm_mean", "head_dir_residual_deg_mean",
            "tracking_loss_frames", "recenter_frames", "degenerate_frames",
        ])
        for t in trials:
            norm = t.values("dist_sum_norm")
            writer.writerow([
                t.name, t.recorded_at, t.participant, t.trial_index, t.condition,
                t.stimulus, t.text("vertex_input_source"), t.text("enabled_conditions"),
                t.text("follows_spec_counterbalance"),
                t.text("distinguish_self_and_other_by_color"),
                f"{t.number('registration_residual_rms_m'):.6f}",
                f"{t.number('characteristic_length_B_m'):.6f}",
                f"{t.number('body_scale_factor'):.6f}",
                len(norm),
                f"{mean(norm):.6f}",
                f"{st.median(norm):.6f}" if norm else "",
                f"{st.pstdev(norm):.6f}" if len(norm) > 1 else "",
                f"{mean(t.values('dist_V0')):.6f}",
                f"{mean(t.values('dist_V1')):.6f}",
                f"{mean(t.values('dist_V2')):.6f}",
                f"{mean(t.values('proc_residual_norm')):.6f}",
                f"{mean(t.values('head_dir_residual_deg')):.6f}",
                t.tracking_loss_count(), t.recenter_count(), t.degenerate_count(),
            ])

    per_segment = os.path.join(out_dir, "summary_segments.csv")
    with io.open(per_segment, "w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow([
            "file", "participant_id", "condition", "stimulus_id", "segment",
            "frames", "dist_sum_norm_mean", "dist_sum_norm_sd",
            "dist_V0_mean", "dist_V1_mean", "dist_V2_mean",
        ])
        for t in trials:
            for segment in SEGMENTS:
                norm = t.values("dist_sum_norm", segment)
                if not norm:
                    continue
                writer.writerow([
                    t.name, t.participant, t.condition, t.stimulus, segment,
                    len(norm), f"{mean(norm):.6f}",
                    f"{st.pstdev(norm):.6f}" if len(norm) > 1 else "",
                    f"{mean(t.values('dist_V0', segment)):.6f}",
                    f"{mean(t.values('dist_V1', segment)):.6f}",
                    f"{mean(t.values('dist_V2', segment)):.6f}",
                ])

    print(f"  表: {per_trial}")
    print(f"  表: {per_segment}")


def print_report(trials: list[Trial]) -> None:
    print()
    print("=== 試行ごとの要約 ===")
    print("時刻              被験者 試行 条件 刺激      Reg残差  誤差(平均) 追跡切れ 再センタ")
    print("-" * 92)
    for t in trials:
        norm = t.values("dist_sum_norm")
        stamp = t.recorded_at[:19] if t.recorded_at else "?"
        print(f"{stamp:19s} {t.participant:5s} {t.trial_index:>3s}  {t.condition:3s} "
              f"{t.stimulus:9s} {t.number('registration_residual_rms_m'):7.4f} "
              f"{mean(norm):9.3f} {t.tracking_loss_count():7d} {t.recenter_count():7d}")

    print()
    print("=== 条件ごと（単純平均。下の注意を読んでから解釈すること）===")
    by_condition: dict[str, list[float]] = defaultdict(list)
    for t in trials:
        by_condition[t.condition].extend(t.values("dist_sum_norm"))

    for condition in sorted(by_condition):
        vals = by_condition[condition]
        trial_count = sum(1 for t in trials if t.condition == condition)
        print(f"  {condition}: 平均 {mean(vals):.3f}  中央 {st.median(vals):.3f}  "
              f"試行数 {trial_count}")

    warn_interpretation(trials)


def warn_interpretation(trials: list[Trial]) -> None:
    """この表から条件の差を結論できない理由を、データから判定して出す。

    集計を出すだけだと「C1 より C3 が小さい」と読まれてしまう。
    交絡が残っているかどうかはログに書いてあるので、黙って出さない。
    """
    print()
    print("=== 解釈上の注意 ===")

    issues = []

    participants = {t.participant for t in trials}
    if len(participants) < 2:
        issues.append(
            f"被験者が {len(participants)} 名（{', '.join(sorted(participants))}）。"
            "条件間の差と個人内のばらつきを分離できない。")

    if any(t.text("follows_spec_counterbalance") == "0" for t in trials):
        cycles = {t.text("counterbalance_cycle_length") for t in trials}
        issues.append(
            "仕様書 §5.5 の割付ではない試行がある（follows_spec_counterbalance = 0）。"
            f"条件-刺激対応の均衡は保証されない。周期 = {', '.join(sorted(cycles))} 名。")

    # 条件ごとに使われた刺激が違えば、条件と刺激が交絡する。
    stimuli_by_condition = defaultdict(set)
    for t in trials:
        stimuli_by_condition[t.condition].add(t.stimulus)
    distinct = {c: s for c, s in stimuli_by_condition.items() if s}
    if len({frozenset(s) for s in distinct.values()}) > 1:
        detail = "  ".join(f"{c}={'/'.join(sorted(s))}" for c, s in sorted(distinct.items()))
        issues.append(f"条件ごとに違う刺激が使われている。差が条件由来か刺激由来か分離できない: {detail}")

    if any(t.text("distinguish_self_and_other_by_color") == "1" for t in trials):
        issues.append(
            "自他を色で区別した試行がある。これは仕様書 §0.3 でスコープ外"
            "（実験 2 の要因）であり、§4.2 は実験 1 では自他同色を求めている。")

    sources = {t.text("vertex_input_source") for t in trials if t.text("vertex_input_source")}
    if len(sources) > 1:
        issues.append(
            f"手の頂点の入力源が混在している: {', '.join(sorted(sources))}。"
            "頂点の定義が違うため、追従誤差に系統的なオフセットが乗る。")

    # Registration 残差が追従誤差の下限を決めるため、ばらつきが大きいと
    # 条件の差が残差の差に埋もれる。
    residuals = [t.number("registration_residual_rms_m") for t in trials]
    residuals = [r for r in residuals if not math.isnan(r)]
    if residuals and max(residuals) > 2 * max(min(residuals), 1e-9):
        issues.append(
            f"Registration 残差が試行間で {min(residuals):.4f} - {max(residuals):.4f} m と"
            "開いている。残差は追従誤差の下限を決めるので、残差の差が条件の差に見える。")

    if len(trials) > 2 and len(participants) == 1:
        first = mean(trials[0].values("dist_sum_norm"))
        last = mean(trials[-1].values("dist_sum_norm"))
        if first > last * 1.3:
            issues.append(
                f"同一被験者で誤差が時間順に減っている（{first:.3f} -> {last:.3f}）。"
                "練習効果と条件の効果が混ざっている。")

    if issues:
        for i, text in enumerate(issues, 1):
            print(f"  {i}. {text}")
    else:
        print("  検出した交絡はない。")


# ---------------------------------------------------------------------------
# 図
# ---------------------------------------------------------------------------


def style(palette: dict) -> None:
    plt.rcParams.update({
        "figure.facecolor": palette["surface"],
        "axes.facecolor": palette["surface"],
        "savefig.facecolor": palette["surface"],
        "font.family": "sans-serif",
        "font.sans-serif": ["Segoe UI", "DejaVu Sans", "sans-serif"],
        "font.size": 9,
        "text.color": palette["ink"],
        "axes.labelcolor": palette["ink2"],
        "axes.edgecolor": palette["axis"],
        "axes.linewidth": 0.8,
        "axes.titlesize": 11,
        "axes.titleweight": "semibold",
        "axes.titlecolor": palette["ink"],
        "axes.titlelocation": "left",
        "axes.titlepad": 10,
        "axes.spines.top": False,
        "axes.spines.right": False,
        "xtick.color": palette["muted"],
        "ytick.color": palette["muted"],
        "xtick.labelcolor": palette["ink2"],
        "ytick.labelcolor": palette["ink2"],
        "xtick.major.size": 0,
        "ytick.major.size": 0,
        # 格子は実線のハーフトーン。破線にすると「閾値」のように読まれる。
        "grid.color": palette["grid"],
        "grid.linewidth": 0.6,
        "grid.linestyle": "-",
        "legend.frameon": False,
        "legend.fontsize": 9,
        "figure.dpi": 140,
    })


def save(fig, out_dir: str, name: str) -> None:
    path = os.path.join(out_dir, name)
    try:
        fig.savefig(path, bbox_inches="tight")
        print(f"  図: {path}")
    except OSError as error:
        # Windows では画像ビューアで開いたままだと書き込めない。
        # 1 枚のために残り全部を落とさない。
        print(f"  [保存できません] {path}: {error}")
        print("    その図を開いているアプリを閉じてから、もう一度実行してください。")
    finally:
        plt.close(fig)


def fig_error_by_segment(trials: list[Trial], palette: dict, out_dir: str) -> None:
    """条件 × 区間の平均誤差。区間ごとに条件を並べる。"""
    conditions = sorted({t.condition for t in trials})
    if not conditions:
        return

    fig, ax = plt.subplots(figsize=(7.2, 4.0))
    ax.set_axisbelow(True)
    ax.yaxis.grid(True)

    width = 0.8 / len(conditions)
    for i, condition in enumerate(conditions):
        means, errs = [], []
        for segment in SEGMENTS:
            per_trial = [mean(t.values("dist_sum_norm", segment))
                         for t in trials if t.condition == condition]
            per_trial = [v for v in per_trial if not math.isnan(v)]
            means.append(mean(per_trial) if per_trial else 0.0)
            errs.append(st.pstdev(per_trial) if len(per_trial) > 1 else 0.0)

        x = [j + (i - (len(conditions) - 1) / 2) * width for j in range(len(SEGMENTS))]
        ax.bar(x, means, width * 0.92, label=condition,
               color=palette["series"][i % len(palette["series"])],
               edgecolor=palette["surface"], linewidth=1.5)

        # ばらつきは試行間の標準偏差。試行が 1 本の条件では描かない。
        if any(errs):
            ax.errorbar(x, means, yerr=errs, fmt="none",
                        ecolor=palette["muted"], elinewidth=1.0, capsize=3)

        # 値は全点に書かず、各条件の最大の区間だけ直接ラベルする。
        peak = means.index(max(means))
        ax.annotate(f"{means[peak]:.2f}", (x[peak], means[peak]),
                    textcoords="offset points", xytext=(0, 6),
                    ha="center", fontsize=8, color=palette["ink2"])

    ax.set_xticks(range(len(SEGMENTS)))
    ax.set_xticklabels([SEGMENT_LABELS[s] for s in SEGMENTS])
    ax.set_ylabel("Following error  (sum of 3 vertices / body size L)")
    ax.set_title("Following error by segment and condition")
    ax.legend(title=None, loc="upper left")
    fig.text(0.0, -0.06,
             "Bars are means across trials; whiskers are between-trial SD. "
             "Lower is closer following. No threshold applied.",
             fontsize=8, color=palette["muted"])
    save(fig, out_dir, "fig1_error_by_segment.png")


def latest_session(trials: list[Trial], gap_minutes: float = 5.0) -> list[Trial]:
    """直近のセッション。記録時刻が gap 以上空いたところを切れ目とみなす。

    時間推移の図は 1 試行 1 枚になるので、全試行を並べると縦に伸びすぎて
    読めなくなる（20 試行で 3400 px を超えた）。既定は直近のセッションだけにする。
    """
    import datetime as dt

    def parse(trial: Trial):
        try:
            return dt.datetime.fromisoformat(trial.recorded_at)
        except ValueError:
            return None

    stamps = [parse(t) for t in trials]
    if any(s is None for s in stamps):
        return trials[-4:]

    start = 0
    for i in range(1, len(trials)):
        if (stamps[i] - stamps[i - 1]).total_seconds() > gap_minutes * 60:
            start = i

    return trials[start:]


def fig_timeseries(trials: list[Trial], palette: dict, out_dir: str) -> None:
    """試行ごとの誤差の時間推移。区間の切れ目を帯で示す。"""
    if not trials:
        return

    count = len(trials)
    cols = 2 if count > 1 else 1
    rows = (count + cols - 1) // cols
    fig, axes = plt.subplots(rows, cols, figsize=(6.4 * cols, 2.5 * rows),
                             squeeze=False, sharey=True)

    for index, trial in enumerate(trials):
        ax = axes[index // cols][index % cols]
        ax.set_axisbelow(True)
        ax.yaxis.grid(True)

        times, vals = trial.series("dist_sum_norm")
        bounds = trial.segment_bounds()

        # 解析に使わない区間（基準姿勢・導入）を薄く塗って区別する。
        for phase, start, end in bounds:
            if phase in ("baseline", "lead_in"):
                ax.axvspan(start, end, color=palette["grid"], alpha=0.55, linewidth=0)
            else:
                ax.axvline(start, color=palette["axis"], linewidth=0.8)
                ax.annotate(phase.replace("segment_", "S"), (start, 1.0),
                            xycoords=("data", "axes fraction"),
                            textcoords="offset points", xytext=(3, -11),
                            fontsize=8, color=palette["muted"])

        ax.plot(times, vals, linewidth=1.4,
                color=palette["series"][0], solid_capstyle="round")

        ax.set_title(f"{trial.participant}  trial {trial.trial_index}  "
                     f"{trial.condition}  stim={trial.stimulus}")
        ax.set_xlabel("Time in trial (s)")
        if index % cols == 0:
            ax.set_ylabel("Error / L")

    for index in range(count, rows * cols):
        axes[index // cols][index % cols].axis("off")

    fig.suptitle(f"Following error over time - {count} trial(s)"
                 "  (shaded = not analysed; S1-S4 are the analysed segments)",
                 x=0.0, ha="left", fontsize=11, fontweight="semibold",
                 color=palette["ink"])
    fig.tight_layout(rect=(0, 0, 1, 0.97))
    save(fig, out_dir, "fig2_error_timeseries.png")


def fig_registration_vs_error(trials: list[Trial], palette: dict, out_dir: str) -> None:
    """Registration 残差と誤差の関係。残差が誤差の下限を決めているかを見る。"""
    points = [(t.number("registration_residual_rms_m"), mean(t.values("dist_sum_norm")), t)
              for t in trials]
    points = [p for p in points if not math.isnan(p[0]) and not math.isnan(p[1])]
    if len(points) < 2:
        return

    fig, ax = plt.subplots(figsize=(6.0, 4.0))
    ax.set_axisbelow(True)
    ax.grid(True)

    conditions = sorted({t.condition for _, _, t in points})
    for i, condition in enumerate(conditions):
        xs = [x for x, _, t in points if t.condition == condition]
        ys = [y for _, y, t in points if t.condition == condition]
        ax.plot(xs, ys, linestyle="none", marker="o", markersize=7,
                color=palette["series"][i % len(palette["series"])],
                markeredgecolor=palette["surface"], markeredgewidth=1.5,
                label=condition)

    ax.set_xlabel("Registration residual RMS (m)")
    ax.set_ylabel("Mean following error / L")
    ax.set_title("Registration quality sets a floor on following error")
    ax.legend(loc="upper left")
    fig.text(0.0, -0.06,
             "Each point is one trial. A poor baseline hold inflates the residual, "
             "which inflates the error regardless of how well the task was performed.",
             fontsize=8, color=palette["muted"])
    save(fig, out_dir, "fig3_registration_vs_error.png")


VERTEX_COLUMNS = [
    ("dist_V0", "V0 chin"),
    ("dist_V1", "V1 left hand"),
    ("dist_V2", "V2 right hand"),
]


def select_trial(trials: list[Trial], spec: str) -> Trial:
    """試行を 1 本選ぶ。spec はファイル名の一部、または last。"""
    if spec in ("last", "latest"):
        return trials[-1]

    matches = [t for t in trials if spec in t.name]
    if len(matches) == 1:
        return matches[0]

    if not matches:
        print(f"\n'{spec}' に一致する試行がありません。候補:")
    else:
        print(f"\n'{spec}' に {len(matches)} 本一致しました。1 本に絞ってください:")
        trials = matches

    for t in trials:
        print(f"  {t.name}")
    sys.exit(1)


def fig_vertex_timeseries(trial: Trial, palette: dict, out_dir: str) -> str:
    """1 試行の誤差を 3 頂点に分けて時間推移で見る。

    3 本を重ねて描く。同じ時刻にどの頂点が誤差を担っているかを比べたいので、
    上下に分けるより重ねたほうが読める。単位は m（正規化しない）。
    3 頂点は同じ単位・同じスケールなので、そのまま比較できる。
    """
    fig, ax = plt.subplots(figsize=(9.0, 4.4))
    ax.set_axisbelow(True)
    ax.yaxis.grid(True)

    bounds = trial.segment_bounds()
    for phase, start, end in bounds:
        if phase in ("baseline", "lead_in"):
            ax.axvspan(start, end, color=palette["grid"], alpha=0.55, linewidth=0)
        else:
            ax.axvline(start, color=palette["axis"], linewidth=0.8)
            ax.annotate(phase.replace("segment_", "S"), (start, 1.0),
                        xycoords=("data", "axes fraction"),
                        textcoords="offset points", xytext=(4, -12),
                        fontsize=8, color=palette["muted"])

    for i, (column, label) in enumerate(VERTEX_COLUMNS):
        times, vals = trial.series(column)
        if not times:
            continue
        colour = palette["series"][i]
        ax.plot(times, vals, linewidth=1.5, color=colour,
                solid_capstyle="round", label=label)

        # 系列が 3 本なので、凡例に加えて線の右端にも名前を置く。
        ax.annotate(label.split(" ", 1)[0], (times[-1], vals[-1]),
                    textcoords="offset points", xytext=(6, -3),
                    fontsize=8, color=colour)

    ax.set_xlabel("Time in trial (s)")
    ax.set_ylabel("Vertex error (m)")
    ax.set_ylim(0, 0.15)
    ax.set_title(f"Per-vertex error over time - {trial.participant} trial {trial.trial_index}  "
                 f"{trial.condition}  stim={trial.stimulus}")
    # 凡例は軸の下に置く。左上だと区間ラベル（S1..S4）と重なる。
    ax.legend(loc="upper center", bbox_to_anchor=(0.5, -0.16), ncols=3)
    ax.margins(x=0.04)
    fig.text(0.0, -0.17,
             "Absolute metres, so the three vertices are comparable. "
             "Shaded = not analysed. No threshold applied.",
             fontsize=8, color=palette["muted"])

    name = f"fig5_{trial.name}_vertices.png"
    save(fig, out_dir, name)
    return name


def trial_statistics(trial: Trial) -> list[dict]:
    """1 試行の頂点ごと・区間ごとの平均と分散。

    分散は母分散（その試行そのものの散らばり）。標本分散ではない。
    標準偏差も併記する。単位が m のままで読めるため。
    """
    rows = []
    scopes = [("whole_logged", None), ("analysed_segments", "ALL")] + \
             [(s, s) for s in SEGMENTS]

    for scope_name, segment in scopes:
        for column, label in VERTEX_COLUMNS + [("dist_sum", "sum of 3"),
                                               ("dist_sum_norm", "sum / L")]:
            if segment is None:
                # 記録された全期間（導入区間を含む）。
                _, vals = trial.series(column)
            elif segment == "ALL":
                vals = trial.values(column)
            else:
                vals = trial.values(column, segment)

            if not vals:
                continue

            rows.append({
                "scope": scope_name,
                "metric": label,
                "column": column,
                "frames": len(vals),
                "mean": st.mean(vals),
                "variance": st.pvariance(vals),
                "sd": st.pstdev(vals),
                "min": min(vals),
                "max": max(vals),
            })

    return rows


def print_trial_statistics(trial: Trial, rows: list[dict]) -> None:
    print()
    print(f"=== 試行の統計: {trial.name} ===")
    print(f"  被験者 {trial.participant} / 試行 {trial.trial_index} / 条件 {trial.condition} "
          f"/ 刺激 {trial.stimulus}")
    print(f"  Registration 残差 {trial.number('registration_residual_rms_m'):.4f} m / "
          f"体格 L {trial.number('characteristic_length_B_m'):.4f} m")
    print()
    print("  範囲                 指標          フレーム    平均       分散        標準偏差    最小      最大")
    print("  " + "-" * 94)

    labels = {
        "whole_logged": "全期間(記録全体)",
        "analysed_segments": "解析区間のみ",
        "segment_1": "  区間1 複合",
        "segment_2": "  区間2 並進",
        "segment_3": "  区間3 手",
        "segment_4": "  区間4 複合",
    }

    last_scope = None
    for r in rows:
        scope = labels.get(r["scope"], r["scope"])
        shown = scope if r["scope"] != last_scope else ""
        last_scope = r["scope"]
        print(f"  {shown:20s} {r['metric']:13s} {r['frames']:6d}  "
              f"{r['mean']:9.5f}  {r['variance']:10.6f}  {r['sd']:9.5f}  "
              f"{r['min']:8.5f}  {r['max']:8.5f}")

    print()
    print("  分散は母分散（その試行そのものの散らばり）。標本分散ではない。")
    print("  dist_V* と dist_sum は m、sum / L は体格で割った無次元量。")


def write_trial_statistics(trial: Trial, rows: list[dict], out_dir: str) -> None:
    path = os.path.join(out_dir, f"trial_{trial.name}_stats.csv")
    with io.open(path, "w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=[
            "scope", "metric", "column", "frames", "mean", "variance", "sd", "min", "max"])
        writer.writeheader()
        for r in rows:
            writer.writerow(r)
    print(f"  表: {path}")


def fig_error_by_vertex(trials: list[Trial], palette: dict, out_dir: str) -> None:
    """頂点ごとの誤差。首と手のどちらが誤差を支配しているかを見る。"""
    conditions = sorted({t.condition for t in trials})
    if not conditions:
        return

    columns = [("dist_V0", "V0 chin"), ("dist_V1", "V1 left hand"), ("dist_V2", "V2 right hand")]

    fig, ax = plt.subplots(figsize=(6.4, 4.0))
    ax.set_axisbelow(True)
    ax.yaxis.grid(True)

    width = 0.8 / len(conditions)
    for i, condition in enumerate(conditions):
        means = []
        for column, _ in columns:
            per_trial = [mean(t.values(column)) for t in trials if t.condition == condition]
            per_trial = [v for v in per_trial if not math.isnan(v)]
            means.append(mean(per_trial) if per_trial else 0.0)

        x = [j + (i - (len(conditions) - 1) / 2) * width for j in range(len(columns))]
        ax.bar(x, means, width * 0.92, label=condition,
               color=palette["series"][i % len(palette["series"])],
               edgecolor=palette["surface"], linewidth=1.5)

    ax.set_xticks(range(len(columns)))
    ax.set_xticklabels([label for _, label in columns])
    ax.set_ylabel("Mean vertex error (m)")
    ax.set_title("Which vertex carries the error")
    ax.legend(loc="upper left")
    fig.text(0.0, -0.06,
             "Absolute metres, not normalised, so the three vertices are comparable.",
             fontsize=8, color=palette["muted"])
    save(fig, out_dir, "fig4_error_by_vertex.png")


# ---------------------------------------------------------------------------


def default_logs_dir() -> str:
    base = os.path.join(os.path.expanduser("~"), "AppData", "LocalLow",
                        "DefaultCompany", "My project")
    return os.path.join(base, "logs-quicktest")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--logs", default=default_logs_dir(),
                        help="試行 CSV のあるフォルダ（既定は動作テストのログ）")
    parser.add_argument("--out", default=os.path.join(os.path.dirname(__file__), "out"),
                        help="表と図の出力先")
    parser.add_argument("--dark", action="store_true", help="暗い背景の図を出す")
    parser.add_argument("--timeseries", default="last",
                        help="時間推移の図に載せる試行: last（直近セッション, 既定）/ all / 本数")
    parser.add_argument("--trial", default="last",
                        help="3 頂点別の図と統計を出す試行。ファイル名の一部、または last。"
                             "list を渡すと試行の一覧だけ出す")
    args = parser.parse_args()

    print(f"読み込み: {args.logs}")
    trials = load_trials(args.logs)
    if not trials:
        sys.exit("試行 CSV が見つかりませんでした。")

    print(f"  試行 {len(trials)} 本")
    os.makedirs(args.out, exist_ok=True)

    palette = DARK if args.dark else LIGHT
    style(palette)

    if args.timeseries == "all":
        shown = trials
    elif args.timeseries.isdigit():
        shown = trials[-int(args.timeseries):]
    else:
        shown = latest_session(trials)

    if args.trial == "list":
        print()
        print("=== 試行の一覧（--trial にファイル名の一部を渡す）===")
        for t in trials:
            print(f"  {t.name}")
        return

    write_tables(trials, args.out)
    fig_error_by_segment(trials, palette, args.out)
    fig_timeseries(shown, palette, args.out)
    fig_registration_vs_error(trials, palette, args.out)
    fig_error_by_vertex(trials, palette, args.out)

    # 指定した 1 試行を頂点ごとに詳しく見る。
    target = select_trial(trials, args.trial)
    fig_vertex_timeseries(target, palette, args.out)
    stats = trial_statistics(target)
    write_trial_statistics(target, stats, args.out)

    print_report(trials)
    print_trial_statistics(target, stats)


if __name__ == "__main__":
    main()
