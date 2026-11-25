#!/usr/bin/env python3
"""FullBodyFollow の追従ログの解析（立体視のロバスト性の予備実験）。記述統計だけを出す。

    python analysis/analyze_fullbody.py                    # 既定の保存先の trials/ を読む
    python analysis/analyze_fullbody.py --logs <dir>       # trials/ の場所（または試行のフォルダ 1 つ）
    python analysis/analyze_fullbody.py --include-synthetic  # モック（合成入力）の試行も含める

出力は analysis/out/fullbody/。量の定義と式は analysis/README_fullbody.md。
閾値での二値化、試行の自動除外、検定はしない（analysis/README.md の方針と同じ）。
"""
from __future__ import annotations

import argparse
import csv
import json
import os
import sys
import unicodedata
import warnings
from collections import defaultdict
from pathlib import Path

import numpy as np

PARTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
EDGES = [(a, b) for a in range(5) for b in range(a + 1, 5)]
EDGE_NAMES = [f"{PARTS[a]}_{PARTS[b]}" for a, b in EDGES]
PERIMETER = [1, 8, 9, 5, 0]  # head-rhand, rhand-rfoot, lfoot-rfoot, lhand-lfoot, head-lhand (DisplayState.Perimeter)
EYES = ("left", "right")
# (vertices, perimeter edges, perimeter midpoint markers + midpoint lines) -> label. Same states as the pilot presets (keys 5-9).
PRESETS = {(True, False, False): "points", (False, True, False): "lines", (False, True, True): "lines_mid",
           (True, True, False): "points_lines", (True, True, True): "points_lines_mid"}
CONDITION_ORDER = ["points", "lines", "lines_mid", "points_lines", "points_lines_mid"]
PRIMARY = "ends_out_mid_in_both"
STATES = [PRIMARY, "ends_out_mid_in_one", "all_in", "all_out", "other", "no_eye_record"]
METRICS = ["dist_m", "depth_abs_m", "depth_signed_m", "lateral_m", "lag_dist_m", "lag_depth_abs_m", "lag_depth_signed_m", "lag_lateral_m"]
PHASES = ["before", "during", "after"]


# ---------------------------------------------------------------------------
# 読み込み
# ---------------------------------------------------------------------------

def side_label(side: dict) -> str:
    """Name the display state of one side: a pilot preset label, 'none', 'hidden', or 'custom:<bits>'."""
    if not side.get("enabled", True):
        return "hidden"
    v, e = list(side["vertices"]), list(side["edges"])
    m, l = list(side.get("midpoints") or [False] * 10), list(side.get("midlines") or [False] * 5)
    if not any(v + e + m + l):
        return "none"
    perimeter = [i in PERIMETER for i in range(10)]
    key = (all(v) if any(v) else False,
           True if e == perimeter else (False if not any(e) else None),
           True if m == perimeter and all(l) else (False if not any(m + l) else None))
    if (any(v) and not all(v)) or None in key or key not in PRESETS:
        return "custom:" + "_".join(name + "".join("1" if x else "0" for x in bits) for name, bits in (("V", v), ("E", e), ("M", m), ("L", l)))
    return PRESETS[key]


def read_matrix(path: Path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        header = stream.readline().strip().split(",")
        with warnings.catch_warnings():
            warnings.simplefilter("ignore")
            data = np.loadtxt(stream, delimiter=",", ndmin=2)
    return {name: i for i, name in enumerate(header)}, data


def display_states(meta: dict, events_path: Path) -> dict:
    states = {meta["settings"]["display"]["revision"]: meta["settings"]["display"]}
    if events_path.is_file():
        with events_path.open(encoding="utf-8-sig", newline="") as stream:
            for row in csv.DictReader(stream):
                try:
                    payload = json.loads(row["data_json"])
                except (ValueError, KeyError):
                    continue
                if isinstance(payload, dict) and isinstance(payload.get("state"), dict):
                    states[payload["state"]["revision"]] = payload["state"]
    return states


class Trial:
    """One following trial, reduced to the rows where the partner was shown."""

    def __init__(self, folder: Path):
        self.folder, self.name = folder, folder.name
        self.meta = json.loads((folder / "meta.json").read_text(encoding="utf-8-sig"))
        self.participant = self.meta.get("participant_id") or "(none)"
        col, data = read_matrix(folder / "render_frames.csv")
        if "eyes_valid" not in col:
            raise ValueError("片目ごとの列が無い（app_version 1.1.0 より前のログ）")
        if data.shape[0] == 0:
            raise ValueError("render_frames.csv に行が無い")
        shown_rows = np.flatnonzero(data[:, col["other_shown"]] == 1)
        if shown_rows.size < 2:
            raise ValueError("相手を表示した行が無い")

        def points(side, rows):
            return np.stack([data[rows][:, [col[f"{side}_{part}_{axis}"] for axis in "xyz"]] for part in PARTS], axis=1)

        self.rows = shown_rows
        self.t, self.p = data[shown_rows, col["time_s"]], data[shown_rows, col["playback_time_s"]]
        self.self_pos, self.other_pos = points("self", shown_rows), points("other", shown_rows)
        self.eyes_valid = data[shown_rows, col["eyes_valid"]] == 1
        # Eye position from a view matrix [A | b] with orthonormal A: -A^T b. The sight origin is the midpoint of the two eyes.
        eye_positions = []
        for eye in EYES:
            a = np.stack([data[shown_rows][:, [col[f"{eye}_view_m{r}{c}"] for c in range(3)]] for r in range(3)], axis=1)
            b = data[shown_rows][:, [col[f"{eye}_view_m{r}3"] for r in range(3)]]
            eye_positions.append(-np.einsum("nrc,nr->nc", a, b))
        self.centre = (eye_positions[0] + eye_positions[1]) / 2
        self.centre[~self.eyes_valid] = np.nan
        self.flags = {eye: data[shown_rows][:, [col[f"{eye}_in_other_{name}"] for name in PARTS + ["mid_" + n for n in EDGE_NAMES]]] == 1 for eye in EYES}
        # Contiguous stretches of shown rows; runs and time courses never cross a gap.
        self.block = np.concatenate([[0], np.cumsum(np.diff(shown_rows) != 1)])
        steps = np.diff(self.t)
        self.median_dt = float(np.median(steps))
        self.dt = np.append(np.where(np.diff(self.block) == 0, steps, self.median_dt), self.median_dt)
        # The partner's path as a function of playback time (for the lag-compensated comparison).
        source = np.flatnonzero((data[:, col["other_shown"]] == 1) | (data[:, col["playback_time_s"]] > 0))
        self.p_source, first = np.unique(data[source, col["playback_time_s"]], return_index=True)
        self.other_source = points("other", source[first])
        # Display condition of every row, from the start settings plus the change events.
        states = display_states(self.meta, folder / "events.csv")
        ids = data[shown_rows, col["display_state_id"]].astype(int)
        labels = {i: ((side_label(states[i]["other"]), side_label(states[i]["self"])) if i in states else ("unknown", "unknown")) for i in np.unique(ids)}
        self.other_condition = np.array([labels[i][0] for i in ids], dtype=object)
        self.self_condition = np.array([labels[i][1] for i in ids], dtype=object)

        def element(i, name, count):
            return list((states[i]["other"].get(name) or [False] * count)) if i in states else [False] * count

        lookup_edges = {i: element(i, "edges", 10) for i in np.unique(ids)}
        lookup_mid = {i: element(i, "midpoints", 10) for i in np.unique(ids)}
        self.edge_on = np.array([lookup_edges[i] for i in ids], dtype=bool)
        self.midpoint_on = np.array([lookup_mid[i] for i in ids], dtype=bool)
        hmd_valid = data[:, col["hmd_valid"]] == 1
        delta = data[hmd_valid, col["head_delta_m"]] if hmd_valid.any() else np.array([np.nan])
        yaw = data[:, col["head_yaw_delta_deg"]] if "head_yaw_delta_deg" in col else np.array([np.nan])
        self.quality = {"render_rows": int(data.shape[0]), "shown_rows": int(shown_rows.size), "eyes_valid_share": float(self.eyes_valid.mean()),
                        "hmd_valid_share": float(hmd_valid.mean()), "median_frame_interval_ms": self.median_dt * 1000,
                        "head_delta_mean_m": float(np.mean(delta)), "head_delta_max_m": float(np.max(delta)),
                        "head_yaw_delta_max_abs_deg": float(np.nanmax(np.abs(yaw))) if np.isfinite(yaw).any() else float("nan")}


def find_trials(logs: Path) -> list[Path]:
    if (logs / "meta.json").is_file():
        return [logs]
    if (logs / "trials").is_dir():
        logs = logs / "trials"
    return sorted(d for d in logs.iterdir() if (d / "meta.json").is_file() and (d / "render_frames.csv").is_file()) if logs.is_dir() else []


# ---------------------------------------------------------------------------
# 量の計算
# ---------------------------------------------------------------------------

def error_components(self_pos, target, centre, min_sight):
    """Distance, signed depth (along the line of sight from the eye midpoint to the target) and lateral error. Shapes [N,5,3] -> [N,5]."""
    error = self_pos - target
    dist = np.linalg.norm(error, axis=-1)
    sight = target - centre[:, None, :]
    sight_range = np.linalg.norm(sight, axis=-1)
    with np.errstate(invalid="ignore", divide="ignore"):
        unit = sight / sight_range[..., None]
        depth = np.sum(error * unit, axis=-1)
        lateral = np.linalg.norm(error - depth[..., None] * unit, axis=-1)
    undefined = ~(sight_range >= min_sight) | np.isnan(dist)
    depth[undefined], lateral[undefined] = np.nan, np.nan
    return dist, depth, lateral


def interpolate(x, xp, fp):
    return np.stack([np.interp(x, xp, fp[:, axis]) for axis in range(fp.shape[1])], axis=1)


def estimate_lags(trial: Trial, max_lag: float, step: float):
    """Per part: the delay tau in [0, max_lag] that minimises the mean squared distance between the follower's point
    and the partner's point tau earlier. Uses only rows at least max_lag into the playback, the same rows for every tau."""
    usable = trial.p >= trial.p_source[0] + max_lag
    taus = np.arange(0, max_lag + step / 2, step)
    result = {"lag_s": np.full(5, np.nan), "rms_zero_lag_m": np.full(5, np.nan), "rms_best_lag_m": np.full(5, np.nan), "at_bound": np.zeros(5, bool)}
    if usable.sum() < 2 or trial.p_source.size < 2:
        return result, usable
    for part in range(5):
        cost = np.array([np.mean(np.sum((trial.self_pos[usable, part] - interpolate(trial.p[usable] - tau, trial.p_source, trial.other_source[:, part])) ** 2, axis=1)) for tau in taus])
        best = int(np.argmin(cost))
        result["lag_s"][part], result["rms_zero_lag_m"][part], result["rms_best_lag_m"][part] = taus[best], np.sqrt(cost[0]), np.sqrt(cost[best])
        result["at_bound"][part] = best in (0, len(taus) - 1)
    return result, usable


def compute_metrics(trial: Trial, args) -> None:
    """Fills trial.metrics [N,5,8] (METRICS order), trial.lag, and trial.state [N,10] (index into STATES) for every edge."""
    dist, depth, lateral = error_components(trial.self_pos, trial.other_pos, trial.centre, args.min_sight_distance)
    trial.lag, usable = estimate_lags(trial, args.max_lag, args.lag_step)
    delayed = np.full_like(trial.other_pos, np.nan)
    for part in range(5):
        if np.isfinite(trial.lag["lag_s"][part]):
            delayed[usable, part] = interpolate(trial.p[usable] - trial.lag["lag_s"][part], trial.p_source, trial.other_source[:, part])
    lag_dist, lag_depth, lag_lateral = error_components(trial.self_pos, delayed, trial.centre, args.min_sight_distance)
    trial.metrics = np.stack([dist, np.abs(depth), depth, lateral, lag_dist, np.abs(lag_depth), lag_depth, lag_lateral], axis=-1)
    left, right = trial.flags["left"], trial.flags["right"]
    trial.state = np.full((trial.t.size, 10), STATES.index("other"))
    for edge, (a, b) in enumerate(EDGES):
        mid = 5 + edge
        satisfied = [~f[:, a] & ~f[:, b] & f[:, mid] for f in (left, right)]
        all_in = left[:, a] & left[:, b] & right[:, a] & right[:, b]
        all_out = ~(left[:, a] | left[:, b] | left[:, mid] | right[:, a] | right[:, b] | right[:, mid])
        state = trial.state[:, edge]
        state[all_in], state[all_out] = STATES.index("all_in"), STATES.index("all_out")
        state[satisfied[0] ^ satisfied[1]] = STATES.index("ends_out_mid_in_one")
        state[satisfied[0] & satisfied[1]] = STATES.index(PRIMARY)
        state[~trial.eyes_valid] = STATES.index("no_eye_record")


def summarise(values: np.ndarray) -> dict:
    """Mean and population SD per metric over samples [k,8], ignoring NaN (undefined depth, rows without a lag-compensated value)."""
    out = {"n": int(values.shape[0]), "n_depth": int(np.isfinite(values[:, 1]).sum()), "n_lag": int(np.isfinite(values[:, 4]).sum())}
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)
        mean, sd = np.nanmean(values, axis=0), np.nanstd(values, axis=0)
    for i, name in enumerate(METRICS):
        out[name + "_mean"], out[name + "_sd"] = mean[i], sd[i]
    return out


def across(rows: list[dict], keys: list[str]) -> dict:
    """Mean of the given per-participant (or per-run) means and the SD across them (sample SD, NaN if fewer than two)."""
    out = {}
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)
        for key in keys:
            values = np.array([row[key] for row in rows], dtype=float)
            finite = values[np.isfinite(values)]
            out[key] = float(finite.mean()) if finite.size else float("nan")
            out[key.replace("_mean", "_sd")] = float(finite.std(ddof=1)) if finite.size > 1 else float("nan")
    return out


MEAN_KEYS = [m + "_mean" for m in METRICS]


def find_runs(mask: np.ndarray, block: np.ndarray, condition: np.ndarray):
    """Maximal stretches of consecutive rows where mask holds, without crossing a block gap or a change of display condition."""
    runs, start = [], None
    for i in range(mask.size + 1):
        inside = i < mask.size and mask[i]
        if start is not None and (not inside or block[i] != block[start] or condition[i] != condition[start]):
            runs.append((start, i - 1))
            start = None
        if inside and start is None:
            start = i
    return runs


def analyse(trials: list[Trial], args) -> dict:
    edges = args.edge_indices
    cell_values, cell_seconds, cell_trials = defaultdict(list), defaultdict(float), defaultdict(set)
    part_values = defaultdict(list)
    runs, courses = [], defaultdict(list)
    bins = np.arange(-args.pre_s, args.post_s + args.bin_s / 2, args.bin_s)
    centres = (bins[:-1] + bins[1:]) / 2
    for trial in trials:
        compute_metrics(trial, args)
        conditions = np.array([f"{o}|{s}" for o, s in zip(trial.other_condition, trial.self_condition)], dtype=object)
        for condition in np.unique(conditions):
            rows = conditions == condition
            for part in range(5):
                part_values[(trial.participant, trial.name, condition, PARTS[part])].append(trial.metrics[rows, part])
        for edge in edges:
            a, b = EDGES[edge]
            group = np.array([f"{c}|{int(e)}|{int(m)}" for c, e, m in zip(conditions, trial.edge_on[:, edge], trial.midpoint_on[:, edge])], dtype=object)
            for key in np.unique(group):
                for index, state in enumerate(STATES):
                    rows = (group == key) & (trial.state[:, edge] == index)
                    if not rows.any():
                        continue
                    other, self_, edge_on, mid_on = key.split("|")
                    seconds = float(trial.dt[rows].sum())
                    for part in (a, b):
                        cell = (trial.participant, other, self_, EDGE_NAMES[edge], edge_on, mid_on, state, PARTS[part])
                        cell_values[cell].append(trial.metrics[rows, part])
                        cell_seconds[cell] += seconds
                        cell_trials[cell].add(trial.name)
                        pooled = (trial.participant, other, self_, "ALL", "", "", state, "ALL")
                        cell_values[pooled].append(trial.metrics[rows, part])
                        cell_trials[pooled].add(trial.name)
                    cell_seconds[(trial.participant, other, self_, "ALL", "", "", state, "ALL")] += seconds
            # Runs of the primary state, with the stretch before and after, and the time course around entry and exit.
            primary = trial.state[:, edge] == STATES.index(PRIMARY)
            for first, last in find_runs(primary, trial.block, group):
                duration = float(trial.t[last] - trial.t[first] + trial.dt[last])
                if duration < args.min_run_s:
                    continue
                same_block = trial.block == trial.block[first]
                # Censored: the state was already on at the first row we can see (start of the shown stretch, or a display change mid-state), or still on at the last.
                censored_start = first == 0 or trial.block[first - 1] != trial.block[first] or primary[first - 1]
                censored_end = last == trial.t.size - 1 or trial.block[last + 1] != trial.block[last] or primary[last + 1]
                during = np.zeros(trial.t.size, bool)
                during[first:last + 1] = True
                masks = {"before": same_block & ~primary & (trial.t >= trial.t[first] - args.window_s) & (trial.t < trial.t[first]),
                         "during": during,
                         "after": same_block & ~primary & (trial.t > trial.t[last]) & (trial.t <= trial.t[last] + args.window_s)}
                other, self_, edge_on, mid_on = group[first].split("|")
                base = {"participant": trial.participant, "trial": trial.name, "other_condition": other, "self_condition": self_, "edge": EDGE_NAMES[edge],
                        "edge_on": edge_on, "midpoint_on": mid_on, "t_in_s": trial.t[first], "t_out_s": trial.t[last], "duration_s": duration,
                        "playback_in_s": trial.p[first], "n_rows": last - first + 1, "censored_start": int(censored_start), "censored_end": int(censored_end)}
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore", RuntimeWarning)
                    for label, parts in ((PARTS[a], [a]), (PARTS[b], [b]), ("both", [a, b])):
                        row = dict(base, part=label)
                        for phase in PHASES:
                            values = trial.metrics[masks[phase]][:, parts]  # [k, parts, 8]
                            row[f"{phase}_n_rows"] = int(masks[phase].sum())
                            means = np.nanmean(np.nanmean(values, axis=0), axis=0) if values.shape[0] else np.full(len(METRICS), np.nan)
                            for i, name in enumerate(METRICS):
                                row[f"{phase}_{name}"] = means[i]
                        runs.append(row)
                    both = np.nanmean(trial.metrics[:, [a, b]], axis=1)  # [N,8]: the two end parts averaged
                    events = [("entry", trial.t[first], censored_start), ("exit", trial.t[last + 1] if not censored_end else np.nan, censored_end)]
                    for align, moment, censored in events:
                        if censored:
                            continue
                        which = np.digitize(trial.t - moment, bins) - 1
                        course = np.full((centres.size, len(METRICS) + 1), np.nan)
                        for k in range(centres.size):
                            rows = same_block & (which == k)
                            if rows.any():
                                course[k, :-1] = np.nanmean(both[rows], axis=0)
                                course[k, -1] = primary[rows].mean()
                        courses[(trial.participant, other, self_, align)].append(course)
    return {"cell_values": cell_values, "cell_seconds": cell_seconds, "cell_trials": cell_trials, "part_values": part_values,
            "runs": runs, "courses": courses, "bin_centres": centres}


# ---------------------------------------------------------------------------
# 表
# ---------------------------------------------------------------------------

def write_csv(path: Path, rows: list[dict]) -> None:
    def text(value):
        if isinstance(value, (float, np.floating)):
            return "" if np.isnan(value) else f"{value:.6g}"
        return str(value)
    path.parent.mkdir(parents=True, exist_ok=True)
    try:
        with path.open("w", encoding="utf-8-sig", newline="") as stream:
            if rows:
                writer = csv.DictWriter(stream, fieldnames=list(rows[0].keys()))
                writer.writeheader()
                writer.writerows({k: text(v) for k, v in row.items()} for row in rows)
        print(f"  表: {path}（{len(rows)} 行）")
    except OSError as error:
        print(f"  [保存できません] {path}: {error}")


def build_tables(trials: list[Trial], result: dict) -> dict:
    tables = {}
    tables["trials"] = [dict(
        {"participant": t.participant, "trial": t.name, "trial_index": t.meta.get("trial_index"), "started_utc": t.meta.get("started_utc"),
         "recording_id": t.meta.get("recording_id"), "performer_id": t.meta.get("performer_id"), "clip_start_s": t.meta.get("clip_start_s"), "clip_end_s": t.meta.get("clip_end_s"),
         "other_conditions": ";".join(sorted(set(t.other_condition))), "self_conditions": ";".join(sorted(set(t.self_condition))),
         "trial_valid": int(bool(t.meta.get("trial_valid"))), "completed": int(bool(t.meta.get("completed"))), "invalid_reason": ";".join(t.meta.get("invalid_reason") or []),
         "input_source": t.meta.get("input_source"), "eye_source": t.meta.get("eye_source"), "app_version": t.meta.get("app_version"),
         "followed_s": float(t.dt.sum())}, **t.quality) for t in trials]
    lag_of = {t.name: t.lag for t in trials}
    tables["trial_parts"] = []
    for (participant, trial, condition, part), chunks in sorted(result["part_values"].items()):
        other, self_ = condition.split("|")
        lag, index = lag_of[trial], PARTS.index(part)
        tables["trial_parts"].append({"participant": participant, "trial": trial, "other_condition": other, "self_condition": self_, "part": part,
                                      "lag_s": lag["lag_s"][index], "lag_at_bound": int(lag["at_bound"][index]),
                                      "rms_zero_lag_m": lag["rms_zero_lag_m"][index], "rms_best_lag_m": lag["rms_best_lag_m"][index],
                                      **summarise(np.concatenate(chunks))})
    names = ["participant", "other_condition", "self_condition", "edge", "edge_on", "midpoint_on", "state", "part"]
    by_participant = []
    for cell in sorted(result["cell_values"]):
        by_participant.append({**dict(zip(names, cell)), "n_trials": len(result["cell_trials"][cell]), "duration_s": result["cell_seconds"][cell],
                               **summarise(np.concatenate(result["cell_values"][cell]))})
    tables["state_by_participant"] = by_participant
    groups = defaultdict(list)
    for row in by_participant:
        groups[tuple(row[n] for n in names[1:])].append(row)
    tables["state_overall"] = [{**dict(zip(names[1:], key)), "n_participants": len(rows), "n_rows_total": sum(r["n"] for r in rows),
                                "duration_s_total": sum(r["duration_s"] for r in rows), **across(rows, MEAN_KEYS)} for key, rows in sorted(groups.items())]
    tables["runs"] = result["runs"]
    # Before / during / after: mean over runs of the run means (two end parts averaged), per edge and pooled over edges.
    phase_rows, per_participant = [], defaultdict(list)
    pooled = defaultdict(list)
    for run in result["runs"]:
        if run["part"] != "both":
            continue
        for edge in (run["edge"], "ALL"):
            pooled[(run["participant"], run["other_condition"], run["self_condition"], edge)].append(run)
    for (participant, other, self_, edge), items in sorted(pooled.items()):
        for phase in PHASES:
            row = {"level": "participant", "participant": participant, "other_condition": other, "self_condition": self_, "edge": edge, "phase": phase,
                   "n_runs": len(items), "n_participants": 1, **across([{m + "_mean": r[f"{phase}_{m}"] for m in METRICS} for r in items], MEAN_KEYS)}
            phase_rows.append(row)
            per_participant[(other, self_, edge, phase)].append(row)
    for (other, self_, edge, phase), rows in sorted(per_participant.items()):
        phase_rows.append({"level": "overall", "participant": "ALL", "other_condition": other, "self_condition": self_, "edge": edge, "phase": phase,
                           "n_runs": sum(r["n_runs"] for r in rows), "n_participants": len(rows), **across(rows, MEAN_KEYS)})
    tables["before_during_after"] = phase_rows
    # Time course around entry and exit: per participant the mean over runs, overall the mean over participants.
    course_rows, per_bin = [], defaultdict(list)
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)
        for (participant, other, self_, align), items in sorted(result["courses"].items()):
            stack = np.stack(items)  # [runs, bins, metrics+1]
            mean, sd, count = np.nanmean(stack, axis=0), np.nanstd(stack, axis=0), np.isfinite(stack[:, :, 0]).sum(axis=0)
            for k, centre in enumerate(result["bin_centres"]):
                row = {"level": "participant", "participant": participant, "other_condition": other, "self_condition": self_, "align": align,
                       "rel_time_s": float(centre), "n_runs": int(count[k]), "n_participants": 1, "frac_in_state": mean[k, -1]}
                for i, name in enumerate(METRICS):
                    row[name + "_mean"], row[name + "_sd"] = mean[k, i], sd[k, i]
                course_rows.append(row)
                if count[k]:
                    per_bin[(other, self_, align, float(centre))].append(row)
    for (other, self_, align, centre), rows in sorted(per_bin.items()):
        course_rows.append({"level": "overall", "participant": "ALL", "other_condition": other, "self_condition": self_, "align": align, "rel_time_s": centre,
                            "n_runs": sum(r["n_runs"] for r in rows), "n_participants": len(rows), "frac_in_state": float(np.nanmean([r["frac_in_state"] for r in rows])),
                            **across(rows, MEAN_KEYS)})
    tables["timecourse"] = course_rows
    return tables


# ---------------------------------------------------------------------------
# 解釈の注意
# ---------------------------------------------------------------------------

def interpretation_warnings(trials: list[Trial], tables: dict) -> list[str]:
    notes = []
    participants = sorted({t.participant for t in trials})
    if len(participants) < 2:
        notes.append(f"被験者が {len(participants)} 名です。「全体」の行は被験者間の平均になっておらず、標準偏差も出ません。")
    synthetic = [t.name for t in trials if t.meta.get("input_source") != "Rebocap" or t.meta.get("eye_source") != "xr_stereo_camera"]
    if synthetic:
        notes.append(f"実機のものでない試行が {len(synthetic)} 本入っています（合成入力、またはモックの目）。人の測定ではありません。")
    bad = [t.name for t in trials if not t.meta.get("trial_valid") or not t.meta.get("completed")]
    if bad:
        notes.append(f"無効または未完了の試行が {len(bad)} 本入っています（自動では除外しません。--only-valid で外せます）：" + "、".join(bad[:5]))
    partial = [t.name for t in trials if t.quality["eyes_valid_share"] < 1]
    if partial:
        notes.append(f"目の行列が無い行を含む試行が {len(partial)} 本あります（その行は状態 no_eye_record、奥行きの成分は空）。")
    changed = [t.name for t in trials if len(set(t.other_condition)) > 1 or len(set(t.self_condition)) > 1]
    if changed:
        notes.append(f"試行の途中で表示条件が変わった試行が {len(changed)} 本あります。行ごとの条件で分けて集計しています。")
    odd = sorted({c for t in trials for c in set(t.other_condition) if c not in CONDITION_ORDER})
    if odd:
        notes.append("相手側の表示が予備実験の 5 条件のどれでもない行があります：" + "、".join(odd[:5]))
    selves = sorted({c for t in trials for c in set(t.self_condition)})
    if len(selves) > 1:
        notes.append("自分側の表示が試行によって違います（" + "、".join(selves[:5]) + "）。表は自分側の表示でも分けています。")
    clips = defaultdict(set)
    for t in trials:
        for condition in set(t.other_condition):
            clips[condition].add((t.meta.get("recording_id"), t.meta.get("clip_start_s"), t.meta.get("clip_end_s")))
    if len(clips) > 1 and len({frozenset(v) for v in clips.values()}) > 1:
        notes.append("表示条件によって、使った録画または再生区間が違います。条件の差と動きの差が分けられません。")
    counts = defaultdict(lambda: defaultdict(int))
    for t in trials:
        for condition in set(t.other_condition):
            counts[t.participant][condition] += 1
    every_condition = {condition for c in counts.values() for condition in c}
    if any(len({c.get(condition, 0) for condition in every_condition}) > 1 for c in counts.values()):
        notes.append("被験者によって、条件ごとの試行数がそろっていません。")
    bound = [(r["trial"], r["part"]) for r in tables["trial_parts"] if r["lag_at_bound"]]
    if bound:
        notes.append(f"遅れの推定値が探索範囲の端（0 または上限）になった試行×部位が {len(bound)} 件あります。その部位の「遅れを補正した誤差」は当てになりません。")
    seconds = sum(r["duration_s"] for r in tables["state_by_participant"] if r["state"] == PRIMARY and r["edge"] == "ALL")
    notes.append(f"「両目とも両端が外・中点が内」の合計は {seconds:.1f} 秒（辺ごとの秒数の和）、区間は {sum(1 for r in tables['runs'] if r['part'] == 'both')} 個です。")
    return notes


# ---------------------------------------------------------------------------
# 図（文字は英語。analysis/README.md の方針と同じ）
# ---------------------------------------------------------------------------

LIGHT = {"surface": "#fcfcfb", "ink": "#0b0b0b", "ink2": "#52514e", "muted": "#898781", "grid": "#e1e0d9", "axis": "#c3c2b7",
         "series": ["#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4"]}
DARK = {"surface": "#1a1a19", "ink": "#f0efec", "ink2": "#c3c2b7", "muted": "#898781", "grid": "#2c2c2a", "axis": "#383835",
        "series": ["#3987e5", "#d95926", "#199e70", "#c98500", "#d55181"]}
CONDITION_LABELS = {"points": "points", "lines": "lines", "lines_mid": "lines + midpoints", "points_lines": "points + lines", "points_lines_mid": "points + lines + midpoints"}
STATE_LABELS = {PRIMARY: "ends out\nmid in\nboth eyes", "ends_out_mid_in_one": "ends out\nmid in\none eye", "all_in": "ends in\nboth eyes",
                "all_out": "ends out\nmid out", "other": "other", "no_eye_record": "no eye\nrecord"}
PANELS = [("dist_m_mean", "Distance error (m)"), ("depth_abs_m_mean", "Depth error, absolute (m)"), ("lateral_m_mean", "Lateral error (m)")]


def figures(tables: dict, out: Path, dark: bool) -> None:
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    palette = DARK if dark else LIGHT
    plt.rcParams.update({"figure.facecolor": palette["surface"], "axes.facecolor": palette["surface"], "savefig.facecolor": palette["surface"],
                         "font.family": "sans-serif", "font.sans-serif": ["Segoe UI", "DejaVu Sans", "sans-serif"], "font.size": 9,
                         "text.color": palette["ink"], "axes.labelcolor": palette["ink2"], "axes.edgecolor": palette["axis"], "axes.linewidth": .8,
                         "axes.titlesize": 10, "axes.titleweight": "semibold", "axes.titlecolor": palette["ink"], "axes.titlelocation": "left",
                         "axes.spines.top": False, "axes.spines.right": False, "xtick.color": palette["muted"], "ytick.color": palette["muted"],
                         "xtick.labelcolor": palette["ink2"], "ytick.labelcolor": palette["ink2"], "xtick.major.size": 0, "ytick.major.size": 0,
                         "grid.color": palette["grid"], "grid.linewidth": .6, "grid.linestyle": "-", "legend.frameon": False, "legend.fontsize": 9, "figure.dpi": 140})

    def colour(condition):  # colour follows the condition, never its position in this run's data
        return palette["series"][CONDITION_ORDER.index(condition)] if condition in CONDITION_ORDER else palette["muted"]

    def label(condition, self_condition, several_selves):
        name = CONDITION_LABELS.get(condition, "other display state")
        return f"{name} (self: {self_condition})" if several_selves else name

    def order(pairs):
        return sorted(pairs, key=lambda c: (CONDITION_ORDER.index(c[0]) if c[0] in CONDITION_ORDER else 99, c))

    def finish(fig, axes, name, handles_from):
        handles, labels = handles_from.get_legend_handles_labels()
        unique = dict(zip(labels, handles))
        if unique:
            fig.legend(unique.values(), unique.keys(), loc="upper left", bbox_to_anchor=(.01, 1.0), ncol=min(len(unique), 5), handlelength=1.4, columnspacing=1.4)
        for axis in np.ravel(axes):
            axis.grid(axis="y")
            axis.set_axisbelow(True)
        path = out / name
        try:
            fig.savefig(path, bbox_inches="tight")
            print(f"  図: {path}")
        except OSError as error:
            print(f"  [保存できません] {path}: {error}")
        finally:
            plt.close(fig)

    # fig1: error by visibility state and display condition (pooled over the analysed edges and their two end parts).
    overall = [r for r in tables["state_overall"] if r["edge"] == "ALL"]
    people = [r for r in tables["state_by_participant"] if r["edge"] == "ALL"]
    conditions = order({(r["other_condition"], r["self_condition"]) for r in overall})
    several = len({c[1] for c in conditions}) > 1
    states = [s for s in STATES if any(r["state"] == s for r in overall)]
    if overall:
        for prefix, title, name in (("", "", "fig1_error_by_state.png"), ("lag_", ", lag-compensated", "fig1b_error_by_state_lag_compensated.png")):
            fig, axes = plt.subplots(1, 3, figsize=(15, 4.4))
            for axis, (metric, heading) in zip(axes, PANELS):
                for k, condition in enumerate(conditions):
                    offset = (k - (len(conditions) - 1) / 2) * .8 / max(len(conditions), 1)
                    xs = [states.index(r["state"]) + offset for r in people if (r["other_condition"], r["self_condition"]) == condition]
                    ys = [r[prefix + metric] for r in people if (r["other_condition"], r["self_condition"]) == condition]
                    axis.plot(xs, ys, "o", ms=3.5, color=colour(condition[0]), alpha=.45, mec="none")
                    rows = [r for r in overall if (r["other_condition"], r["self_condition"]) == condition]
                    axis.plot([states.index(r["state"]) + offset for r in rows], [r[prefix + metric] for r in rows], "o", ms=8, color=colour(condition[0]),
                              mec=palette["surface"], mew=1.5, label=label(*condition, several))
                axis.set_xticks(range(len(states)), [STATE_LABELS[s] for s in states])
                axis.set_title(heading + title)
                axis.set_ylim(bottom=0)
            fig.suptitle("Following error by visibility state of the edge (ends = the edge's two end points, mid = its midpoint; large: mean of participants, small: each participant)",
                         x=.01, y=1.1, ha="left", fontsize=11, fontweight="semibold")
            finish(fig, axes, name, axes[0])

    # fig2: time course around entering and leaving the primary state.
    course = [r for r in tables["timecourse"] if r["level"] == "overall"]
    if course:
        conditions = order({(r["other_condition"], r["self_condition"]) for r in course})
        several = len({c[1] for c in conditions}) > 1
        rows_spec = [("dist_m_mean", "Distance error (m)"), ("depth_abs_m_mean", "Depth error, absolute (m)"), ("frac_in_state", "Share of runs in the state")]
        fig, axes = plt.subplots(len(rows_spec), 2, figsize=(11, 8.4), sharex=True)
        for column, align in enumerate(("entry", "exit")):
            for row, (metric, heading) in enumerate(rows_spec):
                axis = axes[row, column]
                for condition in conditions:
                    items = sorted((r for r in course if r["align"] == align and (r["other_condition"], r["self_condition"]) == condition), key=lambda r: r["rel_time_s"])
                    if items:
                        axis.plot([r["rel_time_s"] for r in items], [r[metric] for r in items], lw=1.8, color=colour(condition[0]), label=label(*condition, several))
                axis.axvline(0, color=palette["axis"], lw=.8)
                axis.set_title(f"{heading} - aligned to {'entering' if align == 'entry' else 'leaving'} the state")
                axis.set_ylim(bottom=0)
                if row == len(rows_spec) - 1:
                    axis.set_xlabel("Time from the event (s)")
        fig.suptitle("Error around 'both ends out of view, midpoint in view (both eyes)'", x=.01, y=1.04, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, axes, "fig2_timecourse.png", axes[0, 0])

    # fig3: estimated following lag per body part.
    parts = tables["trial_parts"]
    if parts:
        conditions = order({(r["other_condition"], r["self_condition"]) for r in parts})
        several = len({c[1] for c in conditions}) > 1
        fig, axis = plt.subplots(figsize=(7.5, 3.8))
        for k, condition in enumerate(conditions):
            offset = (k - (len(conditions) - 1) / 2) * .8 / max(len(conditions), 1)
            # An estimate on the search bound is not an estimate (no minimum inside the range): kept in the table with its flag, left out here.
            rows = [r for r in parts if (r["other_condition"], r["self_condition"]) == condition and np.isfinite(r["lag_s"]) and not r["lag_at_bound"]]
            axis.plot([PARTS.index(r["part"]) + offset for r in rows], [r["lag_s"] for r in rows], "o", ms=3.5, color=colour(condition[0]), alpha=.45, mec="none")
            means = [(i, np.mean([r["lag_s"] for r in rows if r["part"] == part])) for i, part in enumerate(PARTS) if any(r["part"] == part for r in rows)]
            axis.plot([i + offset for i, _ in means], [m for _, m in means], "o", ms=8, color=colour(condition[0]), mec=palette["surface"], mew=1.5, label=label(*condition, several))
        axis.set_xticks(range(5), ["head", "left hand", "right hand", "left foot", "right foot"])
        axis.set_ylabel("Lag (s)")
        axis.set_ylim(bottom=0)
        fig.suptitle("Estimated following lag (large: mean of trials, small: each trial; estimates on the search bound left out)", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, [axis], "fig3_lag.png", axis)

    # fig4: before / during / after the primary state.
    phases = [r for r in tables["before_during_after"] if r["level"] == "overall" and r["edge"] == "ALL"]
    if phases:
        conditions = order({(r["other_condition"], r["self_condition"]) for r in phases})
        several = len({c[1] for c in conditions}) > 1
        fig, axes = plt.subplots(1, 3, figsize=(12, 3.9))
        for axis, (metric, heading) in zip(axes, PANELS):
            for condition in conditions:
                rows = {r["phase"]: r for r in phases if (r["other_condition"], r["self_condition"]) == condition}
                xs = [i for i, phase in enumerate(PHASES) if phase in rows]
                axis.plot(xs, [rows[PHASES[i]][metric] for i in xs], "-o", lw=1.8, ms=7, color=colour(condition[0]), mec=palette["surface"], mew=1.5, label=label(*condition, several))
            axis.set_xticks(range(3), PHASES)
            axis.set_xlim(-.3, 2.3)
            axis.set_title(heading)
            axis.set_ylim(bottom=0)
        fig.suptitle("Error before, during and after 'both ends out of view, midpoint in view (both eyes)'", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, axes, "fig4_before_during_after.png", axes[0])


# ---------------------------------------------------------------------------
# 入口
# ---------------------------------------------------------------------------

def pad(text: str, width: int) -> str:
    """Left-justify to a terminal column width; full-width characters count as two columns."""
    shown = sum(2 if unicodedata.east_asian_width(c) in "FW" else 1 for c in text)
    return text + " " * max(1, width - shown)


def default_logs() -> str:
    return os.path.join(os.environ.get("USERPROFILE", os.path.expanduser("~")), "AppData", "LocalLow", "DefaultCompany", "FullBodyFollow", "trials")


def parse_edges(text: str) -> list[int]:
    if text == "perimeter":
        return list(PERIMETER)
    if text == "all":
        return list(range(10))
    unknown = [name for name in text.split(",") if name not in EDGE_NAMES]
    if unknown:
        raise SystemExit(f"--edges に知らない辺があります：{unknown}。使える名前：{', '.join(EDGE_NAMES)}")
    return [EDGE_NAMES.index(name) for name in text.split(",")]


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--logs", default=default_logs(), help="trials/ のフォルダ、その親、または試行のフォルダ 1 つ")
    parser.add_argument("--out", default=str(Path(__file__).resolve().parent / "out" / "fullbody"), help="出力先")
    parser.add_argument("--include-synthetic", action="store_true", help="合成入力（モック）の試行も含める")
    parser.add_argument("--only-valid", action="store_true", help="trial_valid かつ completed の試行だけを使う")
    parser.add_argument("--participant", action="append", help="この被験者 ID だけを使う（繰り返し指定できる）")
    parser.add_argument("--edges", default="perimeter", help="視野の状態を調べる辺：perimeter（外周 5 本、既定）、all（10 本）、または rhand_rfoot,lfoot_rfoot のような名前の並び")
    parser.add_argument("--max-lag", type=float, default=1.0, help="遅れの探索の上限（秒）")
    parser.add_argument("--lag-step", type=float, default=.005, help="遅れの探索の刻み（秒）")
    parser.add_argument("--min-sight-distance", type=float, default=.1, help="目の中点から相手の頂点までがこれより近い行は、奥行きの成分を出さない（m）")
    parser.add_argument("--window-s", type=float, default=1.0, help="区間の「前」「後」として使う長さ（秒）")
    parser.add_argument("--pre-s", type=float, default=1.0, help="時間推移：出来事の前（秒）")
    parser.add_argument("--post-s", type=float, default=2.0, help="時間推移：出来事の後（秒）")
    parser.add_argument("--bin-s", type=float, default=.1, help="時間推移の区切りの幅（秒）")
    parser.add_argument("--min-run-s", type=float, default=0.0, help="これより短い区間は、区間の表と時間推移に入れない（既定は 0＝すべて入れる）")
    parser.add_argument("--dark", action="store_true", help="暗い背景の図")
    parser.add_argument("--no-figures", action="store_true", help="図を出さない")
    return parser


def main(argv=None) -> int:
    args = build_parser().parse_args(argv)
    args.edge_indices = parse_edges(args.edges)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")
    folders = find_trials(Path(args.logs))
    trials, skipped = [], []
    for folder in folders:
        try:
            meta = json.loads((folder / "meta.json").read_text(encoding="utf-8-sig"))
            if meta.get("kind") != "trial":
                continue
            if meta.get("input_source") != "Rebocap" and not args.include_synthetic:
                skipped.append((folder.name, "合成入力（--include-synthetic で含められる）"))
                continue
            if args.only_valid and not (meta.get("trial_valid") and meta.get("completed")):
                skipped.append((folder.name, "無効または未完了"))
                continue
            if args.participant and (meta.get("participant_id") or "(none)") not in args.participant:
                continue
            trials.append(Trial(folder))
        except (ValueError, KeyError, OSError) as error:
            skipped.append((folder.name, str(error)))
    print(f"ログ：{args.logs}")
    for name, reason in skipped:
        print(f"  [読み飛ばし] {name}：{reason}")
    if not trials:
        print("解析できる試行がありません。")
        return 1
    print(f"試行 {len(trials)} 本、被験者 {len({t.participant for t in trials})} 名")
    result = analyse(trials, args)
    tables = build_tables(trials, result)
    out = Path(args.out)
    for name in ("trials", "trial_parts", "state_by_participant", "state_overall", "runs", "before_during_after", "timecourse"):
        write_csv(out / f"{name}.csv", tables[name])
    parameters = {k: v for k, v in vars(args).items() if k != "edge_indices"}
    parameters.update(edges_analysed=[EDGE_NAMES[i] for i in args.edge_indices], trials=[t.name for t in trials])
    (out / "parameters.json").write_text(json.dumps(parameters, indent=2, ensure_ascii=False), encoding="utf-8")
    if not args.no_figures:
        figures(tables, out, args.dark)

    print("\n「両目とも両端が外・中点が内」と「両目とも両端が内」での誤差（外周の辺とその両端の部位をまとめた、被験者の平均）")
    widths = (20, 20, 22, 8, 9, 10, 10, 10, 18)
    print("  " + "".join(pad(text, width) for text, width in zip(("相手側の表示", "自分側の表示", "状態", "被験者", "秒", "距離 m", "奥行き m", "横 m", "距離(遅れ補正) m"), widths)))
    for row in tables["state_overall"]:
        if row["edge"] == "ALL" and row["state"] in (PRIMARY, "all_in"):
            cells = (row["other_condition"], row["self_condition"], row["state"], str(row["n_participants"]), f"{row['duration_s_total']:.1f}",
                     f"{row['dist_m_mean']:.4f}", f"{row['depth_abs_m_mean']:.4f}", f"{row['lateral_m_mean']:.4f}", f"{row['lag_dist_m_mean']:.4f}")
            print("  " + "".join(pad(text, width) for text, width in zip(cells, widths)))
    print("\n解釈の注意")
    for note in interpretation_warnings(trials, tables):
        print("  - " + note)
    return 0


if __name__ == "__main__":
    sys.exit(main())
