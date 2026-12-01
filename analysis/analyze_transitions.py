#!/usr/bin/env python3
"""FullBodyFollow の、姿勢の移行の再生で行った試行のログの解析。記述統計だけを出す。

    python analysis/analyze_transitions.py                      # 既定の保存先の trials/ を読む
    python analysis/analyze_transitions.py --logs <dir>         # trials/ の場所、その親、または試行のフォルダ 1 つ
    python analysis/analyze_transitions.py --include-synthetic  # モック（合成入力）の試行も含める
    python analysis/analyze_transitions.py --pair A:B           # 条件 A と条件 B の差の表も出す（繰り返し指定できる）

出力は analysis/out/transitions/。量の定義と式は analysis/README_transitions.md。
検定はしない。試行を自動で除外しない（練習の試行と、やり直された回は、集計に入れずに表に残す）。
"""
from __future__ import annotations

import argparse
import csv
import itertools
import json
import os
import sys
import unicodedata
import warnings
from collections import defaultdict
from pathlib import Path

import numpy as np

PARTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
EYES = ("left", "right")
# Frame times are whole milliseconds, so a frame often lies exactly on a limit. Limits are compared with this margin, as the app does.
TIME_TOLERANCE = 1e-6


# ---------------------------------------------------------------------------
# 読み込み
# ---------------------------------------------------------------------------

def read_matrix(path: Path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        header = stream.readline().strip().split(",")
        with warnings.catch_warnings():
            warnings.simplefilter("ignore")
            data = np.loadtxt(stream, delimiter=",", ndmin=2)
    return {name: i for i, name in enumerate(header)}, data


def read_rows(path: Path) -> list[dict]:
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def single(value: float) -> float:
    """A single-precision setting as the app uses it: its decimal value to seven significant digits."""
    return float(f"{value:.7g}")


def display_label(display: dict) -> str:
    """A name for a display state that came without one (a trial run outside a sequence)."""
    def bits(side):
        return "".join("1" if x else "0" for x in side["vertices"]) + ("+edges" if any(side["edges"]) else "") if side.get("enabled", True) else "hidden"
    return f"other{bits(display['other'])}_self{bits(display['self'])}"


class Trial:
    """One trial in transition mode: its metadata, the transitions it played, what was shown, and the follower's frames."""

    def __init__(self, folder: Path, follower_time: str = "tp"):
        self.folder, self.name = folder, folder.name
        meta = self.meta = json.loads((folder / "meta.json").read_text(encoding="utf-8-sig"))
        if meta.get("playback_mode") != "transitions":
            raise ValueError("移行の再生の試行ではない")
        if not (folder / "transitions.csv").is_file():
            raise ValueError("transitions.csv が無い（再生が始まる前に止めた試行）")
        self.table = read_rows(folder / "transitions.csv")
        saved = json.loads((folder / "leader_transitions.json").read_text(encoding="utf-8-sig"))
        self.detection = {name: single(saved["detection"][name]) for name in ("speedThreshold", "speedWindowSeconds", "minMoveSeconds", "minHoldSeconds")}
        self.participant = meta.get("participant_id") or "(none)"
        self.session, self.row, self.block = meta.get("session_id") or "", int(meta.get("sequence_row") or 0), int(meta.get("sequence_block") or 0)
        self.kind, self.attempt = meta.get("sequence_kind") or "", int(meta.get("attempt") or 0)
        self.condition = meta.get("condition") or "(none)"
        shown = meta["settings"]["display"]
        self.display = meta.get("display_name") or display_label(shown)
        other = shown["other"]
        self.other_vertices = [bool(x) and other.get("enabled", True) for x in other["vertices"]]
        # A trial that shows exactly one partner point is the single-part reference of that part.
        self.single_part = self.other_vertices.index(True) if sum(self.other_vertices) == 1 else -1
        own = shown["self"]
        self.own_points = sum(bool(x) for x in own["vertices"]) if own.get("enabled", True) else 0
        self.rate = float(meta.get("playback_rate") or 1)
        self.valid, self.completed = bool(meta.get("trial_valid")), bool(meta.get("completed"))
        self.superseded = False

        col, data = read_matrix(folder / "render_frames.csv")
        for name in ("playback_rec_time_s", "transition_index", "transition_phase", "eyes_valid"):
            if name not in col:
                raise ValueError(f"render_frames.csv に {name} の列が無い（app_version 1.3.0 より前のログ）")
        rows = np.flatnonzero(data[:, col["other_shown"]] == 1)
        if rows.size < 2:
            raise ValueError("相手を表示した行が無い")

        def points(side):
            return np.stack([data[rows][:, [col[f"{side}_{part}_{axis}"] for axis in "xyz"]] for part in PARTS], axis=1)

        self.t, self.rec = data[rows, col["time_s"]], data[rows, col["playback_rec_time_s"]]
        self.index, self.phase = data[rows, col["transition_index"]].astype(int), data[rows, col["transition_phase"]].astype(int)
        self.self_pos, self.other_pos = points("self"), points("other")
        self.eyes_valid = data[rows, col["eyes_valid"]] == 1
        self.inside = {eye: data[rows][:, [col[f"{eye}_in_other_{part}"] for part in PARTS]] == 1 for eye in EYES}
        eye_positions = []
        for eye in EYES:  # eye position from a view matrix [A | b] with orthonormal A: -A^T b
            a = np.stack([data[rows][:, [col[f"{eye}_view_m{r}{c}"] for c in range(3)]] for r in range(3)], axis=1)
            b = data[rows][:, [col[f"{eye}_view_m{r}3"] for r in range(3)]]
            eye_positions.append(-np.einsum("nrc,nr->nc", a, b))
        self.centre = (eye_positions[0] + eye_positions[1]) / 2
        self.centre[~self.eyes_valid] = np.nan
        self.hmd_q = data[rows][:, [col[f"hmd_q{axis}"] for axis in "xyzw"]]
        self.hmd_valid = data[rows, col["hmd_valid"]] == 1
        steps = np.diff(self.t)
        self.median_dt, self.max_dt = float(np.median(steps)), float(np.max(steps))
        # Speed of the partner as it was shown, in session time (for the auxiliary onset criteria).
        self.leader_speed = np.stack([windowed_speed(self.t, self.other_pos[:, j], self.detection["speedWindowSeconds"]) for j in range(5)], axis=1)

        # The follower's own frames. Times: the device timestamps, shifted onto the session clock by the median difference
        # to the receive times (which carry the jitter of the network), or the receive times themselves.
        fcol, frames = read_matrix(folder / "rebocap_frames.csv")
        position = np.stack([frames[:, [fcol[f"{part}_{axis}"] for axis in "xyz"]] for part in PARTS], axis=1)
        keep = np.all(np.isfinite(position), axis=(1, 2))
        frames, position = frames[keep], position[keep]
        receive, stamp = frames[:, fcol["recv_time_s"]], (frames[:, fcol["tp_ms"]] - frames[0, fcol["tp_ms"]]) / 1000.0
        self.clock_offset_spread = float(np.percentile(receive - stamp, 97.5) - np.percentile(receive - stamp, 2.5)) if frames.shape[0] > 1 else float("nan")
        times = stamp + float(np.median(receive - stamp)) if follower_time == "tp" else receive
        forward = np.concatenate([[True], np.diff(times) > 0])
        while not forward.all():  # drop frames whose time does not advance
            times, position = times[forward], position[forward]
            forward = np.concatenate([[True], np.diff(times) > 0])
        self.ft, self.fp = times, position
        self.follower_frames_dropped = int(keep.size - times.size)
        self.follower_speed = np.stack([windowed_speed(times, position[:, j], self.detection["speedWindowSeconds"]) for j in range(5)], axis=1)
        self.display_changed = self._display_changed(folder / "events.csv")

    def _display_changed(self, path: Path) -> bool:
        """True when the display was changed after the playback had started."""
        if not path.is_file():
            return False
        start = float(self.meta.get("playback_start_session_s") or 0)
        return any(row["type"] in ("display_changed", "color_changed", "appearance_changed") and float(row["time_s"]) > start for row in read_rows(path))


def find_trials(logs: Path) -> list[Path]:
    if (logs / "meta.json").is_file():
        return [logs]
    if (logs / "trials").is_dir():
        logs = logs / "trials"
    return sorted(d for d in logs.iterdir() if (d / "meta.json").is_file() and (d / "render_frames.csv").is_file()) if logs.is_dir() else []


# ---------------------------------------------------------------------------
# 量の計算（どれも、渡した配列だけで決まる）
# ---------------------------------------------------------------------------

def windowed_speed(t: np.ndarray, p: np.ndarray, window: float) -> np.ndarray:
    """Speed at every sample: displacement between the first and the last sample inside a window centred on it, over their time difference.
    The same rule as the detection of the leader's transitions (docs/posture_transition_spec.md §4.1)."""
    n, speed, a, b = t.size, np.zeros(t.size), 0, 0
    for i in range(n):
        while t[a] < t[i] - window / 2 - TIME_TOLERANCE:
            a += 1
        b = max(b, i)
        while b + 1 < n and t[b + 1] <= t[i] + window / 2 + TIME_TOLERANCE:
            b += 1
        if b > a:
            speed[i] = np.linalg.norm(p[b] - p[a]) / (t[b] - t[a])
    return speed


def runs_above(t: np.ndarray, speed: np.ndarray, threshold: float, minimum: float) -> list[tuple[int, int]]:
    """(first, last) sample of every stretch at or above the threshold that lasts at least `minimum` from its first to its last sample (§4.2)."""
    runs, i, n = [], 0, t.size
    while i < n:
        if speed[i] < threshold:
            i += 1
            continue
        last = i
        while last + 1 < n and speed[last + 1] >= threshold:
            last += 1
        if t[last] - t[i] >= minimum - TIME_TOLERANCE:
            runs.append((i, last))
        i = last + 1
    return runs


def movement(t: np.ndarray, runs: list[tuple[int, int]], origin: float, limit: float, min_hold: float) -> dict:
    """The movement that follows an event at `origin`: it begins with the first run that starts at or after `origin` (and before `limit`)
    and runs on over later runs that follow within `min_hold`. A run already under way at `origin` means the onset cannot be told."""
    out = {"onset_s": np.nan, "end_s": np.nan, "status": "not_found", "end_censored": 0, "first": -1, "last": -1}
    for k, (first, last) in enumerate(runs):
        if t[first] < origin - TIME_TOLERANCE:
            if t[last] >= origin - TIME_TOLERANCE:
                out["status"] = "moving_at_leader_onset"
                return out
            continue
        if t[first] >= limit:
            break
        end = last
        for later_first, later_last in runs[k + 1:]:
            if t[later_first] - t[end] >= min_hold - TIME_TOLERANCE or t[later_first] >= limit:
                break
            end = later_last
        after = min(end + 1, t.size - 1)
        out.update(onset_s=float(t[first]), end_s=float(min(t[after], limit)), status="ok", end_censored=int(t[after] >= limit), first=first, last=end)
        return out
    return out


def peak_fraction_onset(t: np.ndarray, speed: np.ndarray, start: float, stop: float, floor: float, fraction: float, minimum_peak: float):
    """Auxiliary onset: from the fastest sample in [start, stop), go back while the speed stays at or above `fraction` of that peak.
    Returns (time, status); the search does not go back beyond `floor`."""
    inside = np.flatnonzero((t >= start - TIME_TOLERANCE) & (t < stop))
    if inside.size == 0:
        return np.nan, "not_found"
    peak = inside[int(np.argmax(speed[inside]))]
    if speed[peak] < minimum_peak:
        return np.nan, "not_found"
    level, i = fraction * speed[peak], peak
    while i > 0 and t[i - 1] >= floor - TIME_TOLERANCE and speed[i - 1] >= level:
        i -= 1
    at_floor = i > 0 and t[i - 1] < floor - TIME_TOLERANCE and speed[i - 1] >= level
    return float(t[i]), "at_bound" if at_floor or i == 0 else "ok"


def first_dwell(t: np.ndarray, ok: np.ndarray, start: float, stop: float, dwell: float) -> float:
    """Time of the first sample in [start, stop) that begins a stretch of `ok` samples lasting at least `dwell` (the stretch may not pass `stop`)."""
    rows = np.flatnonzero((t >= start - TIME_TOLERANCE) & (t < stop))
    i = 0
    while i < rows.size:
        if not ok[rows[i]]:
            i += 1
            continue
        k = i
        while k + 1 < rows.size and ok[rows[k + 1]]:
            k += 1
        if t[rows[k]] - t[rows[i]] >= dwell - TIME_TOLERANCE:
            return float(t[rows[i]])
        i = k + 1
    return float("nan")


def overlap(a: tuple[float, float], b: tuple[float, float]) -> tuple[float, float]:
    """Overlap of two movement intervals as a share of the time either moved, and as a share of the shorter interval."""
    both = max(0.0, min(a[1], b[1]) - max(a[0], b[0]))
    lengths = a[1] - a[0], b[1] - b[0]
    either = lengths[0] + lengths[1] - both
    return (both / either if either > 0 else float("nan")), (both / min(lengths) if min(lengths) > 0 else float("nan"))


def rotation_path(q: np.ndarray) -> float:
    """Total angle (degrees) turned through by a sequence of unit quaternions [n, 4]."""
    if q.shape[0] < 2:
        return 0.0
    dots = np.clip(np.abs(np.sum(q[1:] * q[:-1], axis=1)), 0, 1)
    return float(np.degrees(2 * np.arccos(dots)).sum())


def tolerance_key(value: float) -> str:
    return f"e{round(value * 1000):03d}"


def analyse_trial(trial: Trial, args) -> dict:
    """All per-transition quantities of one trial. Times are session seconds unless a name says otherwise."""
    t, det = trial.t, trial.detection
    threshold, min_move, min_hold = det["speedThreshold"], det["minMoveSeconds"], det["minHoldSeconds"]
    follower_runs = [runs_above(trial.ft, trial.follower_speed[:, j], threshold, min_move) for j in range(5)]
    follower_fast = [runs_above(trial.ft, trial.follower_speed[:, j], threshold * args.fixed_factor, min_move) for j in range(5)]
    leader_fast = [runs_above(t, trial.leader_speed[:, j], threshold * args.fixed_factor, min_move) for j in range(5)]
    instant = np.linalg.norm(trial.self_pos - trial.other_pos, axis=-1)  # distance to the partner's point as shown, [rows, 5]
    seen = {"both-out": trial.inside["left"] | trial.inside["right"], "any-out": trial.inside["left"] & trial.inside["right"]}[args.view_rule]
    out = {"transitions": [], "parts": [], "pairs": [], "events": []}

    def shown_at(value: float, first_row: int) -> float:
        """Session time of the first row from `first_row` on that shows the recording at or after the recording time `value`."""
        hits = np.flatnonzero(trial.rec[first_row:] >= value - 1e-9)
        return float(t[first_row + hits[0]]) if hits.size else float("nan")

    # Pass 1: when the leader's transitions were shown.
    shown = []
    for order, row in enumerate(trial.table):
        index = int(row["transition_index"])
        playing = np.flatnonzero((trial.index == index) & (trial.phase == 1))
        holding = np.flatnonzero((trial.index == index) & (trial.phase == 0))
        entry = {"order": order, "index": index, "row": row, "moved": [row[f"{part}_moved"] == "1" for part in PARTS],
                 "hold_start": float(t[holding[0]]) if holding.size else float("nan"), "resume": float(t[playing[0]]) if playing.size else float("nan"),
                 "onset": float("nan"), "end": float("nan"), "part_onset": [float("nan")] * 5, "part_end": [float("nan")] * 5, "target": None, "target_start": None}
        if playing.size:
            entry["onset"], entry["end"] = shown_at(float(row["rec_onset_s"]), playing[0]), shown_at(float(row["rec_end_s"]), playing[0])
            for j, part in enumerate(PARTS):
                if entry["moved"][j]:
                    entry["part_onset"][j], entry["part_end"][j] = shown_at(float(row[f"{part}_rec_onset_s"]), playing[0]), shown_at(float(row[f"{part}_rec_end_s"]), playing[0])
            # The posture the leader holds after this transition: what is shown at the next hold point.
            reached = np.flatnonzero(np.abs(trial.rec[playing[0]:] - float(row["rec_next_hold_s"])) <= 1e-9)
            if reached.size:
                entry["target"] = trial.other_pos[playing[0] + reached[0]]
            if holding.size:
                entry["target_start"] = trial.other_pos[holding[0]]
        shown.append(entry)
    for order, entry in enumerate(shown):
        later = shown[order + 1]["onset"] if order + 1 < len(shown) else float("nan")
        entry["window_end"] = later if np.isfinite(later) else float(t[-1]) + trial.median_dt
        earlier = shown[order - 1]["end"] if order > 0 else float(trial.meta.get("playback_start_session_s") or t[0])
        entry["still_before"] = entry["onset"] - earlier if np.isfinite(entry["onset"]) and np.isfinite(earlier) else float("nan")

    # Pass 2: what the follower did after each transition began.
    for entry in shown:
        row, order, onset, window_end = entry["row"], entry["order"], entry["onset"], entry["window_end"]
        limit_time = entry["end"] + args.time_limit
        moved = [j for j in range(5) if entry["moved"][j]]
        base = {"trial": trial.name, "order": order, "transition_index": entry["index"]}
        record = dict(base, rate=float(row["rate"]), hold_s=float(row["hold_s"]), completed=int(row["completed"]), moved_parts="+".join(PARTS[j] for j in moved), n_moved=len(moved),
                      leader_onset_shown_s=onset, leader_end_shown_s=entry["end"], leader_onset_by_formula_s=float(row["leader_onset_s"]),
                      shown_minus_formula_s=onset - float(row["leader_onset_s"]), leader_duration_s=entry["end"] - onset, still_before_s=entry["still_before"], window_end_s=window_end)
        answered = bool(np.isfinite(onset)) and entry["target"] is not None
        rows = np.flatnonzero((t >= onset - TIME_TOLERANCE) & (t < window_end)) if np.isfinite(onset) else np.array([], int)
        parts = {}
        for j, part in enumerate(PARTS):
            p = dict(base, part=part, leader_moved=int(entry["moved"][j]), leader_onset_s=entry["part_onset"][j], leader_end_s=entry["part_end"][j])
            p["leader_distance_m"] = float(np.linalg.norm(entry["target"][j] - entry["target_start"][j])) if answered and entry["target_start"] is not None else float("nan")
            frames = np.flatnonzero((trial.ft >= onset - TIME_TOLERANCE) & (trial.ft < window_end)) if np.isfinite(onset) else np.array([], int)
            p["follower_path_m"] = float(np.linalg.norm(np.diff(trial.fp[frames, j], axis=0), axis=1).sum()) if frames.size > 1 else float("nan")
            p["error_to_shown_mean_m"] = float(instant[rows, j].mean()) if rows.size else float("nan")
            names = ("onset_s", "end_s", "onset_status", "end_censored", "latency_s", "movement_s", "peak_speed_mps", "onset_peak_s", "onset_peak_status", "leader_onset_peak_s",
                     "latency_peak_s", "onset_fixed_s", "onset_fixed_status", "leader_onset_fixed_s", "latency_fixed_s", "view_event", "outside_at_onset", "exits", "entries")
            p.update({name: (float("nan") if name.endswith(("_s", "_mps")) else "") for name in names})
            if np.isfinite(onset):
                out_rows = ~seen[rows, j]
                changes = np.flatnonzero(np.diff(out_rows.astype(int)) != 0) if rows.size > 1 else np.array([], int)
                p["exits"], p["entries"] = int(sum(out_rows[c + 1] for c in changes)), int(sum(not out_rows[c + 1] for c in changes))
                p["outside_at_onset"] = int(out_rows[0]) if rows.size else ""
                p["view_event"] = ("unknown" if rows.size == 0 or not trial.eyes_valid[rows].all() else "reentry" if p["entries"] else "exit" if p["exits"]
                                   else "outside" if out_rows[0] else "inside")
            if entry["moved"][j] and np.isfinite(onset):
                # Main criterion: the same threshold, window and minimum duration as the detection of the leader's transitions.
                found = movement(trial.ft, follower_runs[j], onset, window_end, min_hold)
                p.update(onset_s=found["onset_s"], end_s=found["end_s"], onset_status=found["status"], end_censored=found["end_censored"],
                         latency_s=found["onset_s"] - entry["part_onset"][j], movement_s=found["end_s"] - found["onset_s"])
                if found["status"] == "ok":
                    p["peak_speed_mps"] = float(trial.follower_speed[found["first"]:found["last"] + 1, j].max())
                    parts[j] = (found["onset_s"], found["end_s"])
                # Auxiliary criterion 1: a share of the peak speed, for the leader as shown and for the follower alike.
                floor = entry["hold_start"] if np.isfinite(entry["hold_start"]) else entry["resume"]
                leader_peak, leader_status = peak_fraction_onset(t, trial.leader_speed[:, j], entry["resume"], window_end, floor, args.peak_fraction, threshold)
                follower_peak, status = peak_fraction_onset(trial.ft, trial.follower_speed[:, j], onset, window_end, floor, args.peak_fraction, threshold)
                p.update(onset_peak_s=follower_peak, onset_peak_status=status if leader_status == "ok" or status != "ok" else "leader_" + leader_status,
                         leader_onset_peak_s=leader_peak, latency_peak_s=follower_peak - leader_peak)
                # Auxiliary criterion 2: the main rule with a higher fixed threshold, again for both.
                leader_fixed = movement(t, leader_fast[j], entry["resume"], window_end, min_hold)
                reference = min([movement(t, leader_fast[k], entry["resume"], window_end, min_hold)["onset_s"] for k in moved], default=float("nan"))
                follower_fixed = movement(trial.ft, follower_fast[j], reference, window_end, min_hold) if np.isfinite(reference) else {"onset_s": float("nan"), "status": "not_found"}
                p.update(onset_fixed_s=follower_fixed["onset_s"], onset_fixed_status=follower_fixed["status"], leader_onset_fixed_s=leader_fixed["onset_s"],
                         latency_fixed_s=follower_fixed["onset_s"] - leader_fixed["onset_s"])
            # Arrival at the posture the leader ends in, per tolerance.
            error = np.linalg.norm(trial.self_pos[:, j] - entry["target"][j], axis=1) if answered else None
            at_limit = np.flatnonzero((t <= limit_time + TIME_TOLERANCE) & (t < window_end) & (t >= onset - TIME_TOLERANCE)) if answered else np.array([], int)
            p["error_min_m"] = float(error[rows].min()) if answered and rows.size else float("nan")
            p["error_at_limit_m"], p["depth_at_limit_m"], p["lateral_at_limit_m"] = float("nan"), float("nan"), float("nan")
            if at_limit.size:
                last = at_limit[-1]
                p["error_at_limit_m"] = float(error[last])
                sight = entry["target"][j] - trial.centre[last]
                distance = np.linalg.norm(sight)
                if np.isfinite(distance) and distance >= args.min_sight_distance:
                    depth = float(np.dot(trial.self_pos[last, j] - entry["target"][j], sight / distance))
                    p["depth_at_limit_m"], p["lateral_at_limit_m"] = depth, float(np.sqrt(max(error[last] ** 2 - depth ** 2, 0)))
            for tolerance in args.tolerances:
                key = tolerance_key(tolerance)
                measured = answered and entry["moved"][j]
                arrival = first_dwell(t, error <= tolerance, onset, window_end, args.dwell) if measured else float("nan")
                p[f"arrival_s_{key}"] = arrival - onset
                p[f"arrival_after_end_s_{key}"] = arrival - entry["part_end"][j] if measured else float("nan")
                p[f"within_limit_{key}"] = (int(arrival <= limit_time + TIME_TOLERANCE) if np.isfinite(arrival) else 0) if measured else ""
                p[f"within_at_onset_{key}"] = int(error[rows[0]] <= tolerance) if measured and rows.size else ""
            out["parts"].append(p)
        # The transition as a whole: completion needs every part the leader moved.
        for tolerance in args.tolerances:
            key = tolerance_key(tolerance)
            arrivals = [q[f"arrival_s_{key}"] for q in out["parts"][-5:] if q["leader_moved"]]
            done = answered and bool(moved) and all(np.isfinite(a) for a in arrivals)
            record[f"completion_s_{key}"] = max(arrivals) if done else float("nan")
            record[f"achieved_{key}"] = int(done and max(arrivals) + onset <= limit_time + TIME_TOLERANCE) if answered and moved else ""
        out["transitions"].append(record)
        # Every two parts the leader moved in this transition: how far apart their latencies are, and how much their movements overlap.
        for a, b in itertools.combinations(moved, 2):
            pa, pb = out["parts"][-5 + a], out["parts"][-5 + b]
            pair = dict(base, part_a=PARTS[a], part_b=PARTS[b], leader_onset_diff_s=entry["part_onset"][a] - entry["part_onset"][b],
                        onset_diff_s=pa["onset_s"] - pb["onset_s"], latency_diff_s=pa["latency_s"] - pb["latency_s"], abs_latency_diff_s=abs(pa["latency_s"] - pb["latency_s"]),
                        latency_peak_diff_s=pa["latency_peak_s"] - pb["latency_peak_s"], latency_fixed_diff_s=pa["latency_fixed_s"] - pb["latency_fixed_s"])
            pair["overlap_of_either"], pair["overlap_of_shorter"] = overlap(parts[a], parts[b]) if a in parts and b in parts else (float("nan"), float("nan"))
            pair["leader_overlap_of_either"], pair["leader_overlap_of_shorter"] = overlap((entry["part_onset"][a], entry["part_end"][a]), (entry["part_onset"][b], entry["part_end"][b]))
            out["pairs"].append(pair)

    # Stays of a partner point outside the view, followed across transitions, and what happens when it comes back.
    for j, part in enumerate(PARTS):
        out_rows = ~seen[:, j]
        starts = np.flatnonzero(np.diff(out_rows.astype(int)) == 1) + 1
        ends = np.flatnonzero(np.diff(out_rows.astype(int)) == -1) + 1
        if out_rows[0] and ends.size:
            starts = np.concatenate([[0], starts])
        for start in starts:
            later = ends[ends > start]
            if later.size == 0:
                continue
            entry_row, exit_row = later[0], start
            order = next((e["order"] for e in shown if e["index"] == trial.index[entry_row]), -1)
            window_end = shown[order]["window_end"] if order >= 0 else float(t[-1]) + trial.median_dt
            event = {"trial": trial.name, "part": part, "exit_s": float(t[exit_row]) if exit_row > 0 else float("nan"), "entry_s": float(t[entry_row]),
                     "outside_s": float(t[entry_row] - t[exit_row]) if exit_row > 0 else float("nan"),
                     "exit_transition_index": int(trial.index[exit_row]), "entry_transition_index": int(trial.index[entry_row]), "entry_phase": int(trial.phase[entry_row]),
                     "leader_moved_at_entry": int(shown[order]["moved"][j]) if order >= 0 else "", "eyes_valid_throughout": int(trial.eyes_valid[exit_row:entry_row + 1].all()),
                     "error_at_exit_m": float(instant[exit_row, j]), "error_at_entry_m": float(instant[entry_row, j]), "error_outside_mean_m": float(instant[exit_row:entry_row, j].mean())}
            before = (t >= t[entry_row] - args.window_s) & (t < t[entry_row]) & trial.hmd_valid
            after = (t >= t[entry_row]) & (t < t[entry_row] + args.window_s) & trial.hmd_valid
            event["head_turn_before_deg"], event["head_turn_after_deg"] = rotation_path(trial.hmd_q[before]), rotation_path(trial.hmd_q[after])
            for tolerance in args.tolerances:
                event[f"reentry_to_tolerance_s_{tolerance_key(tolerance)}"] = first_dwell(t, instant[:, j] <= tolerance, float(t[entry_row]), window_end, args.dwell) - float(t[entry_row])
            out["events"].append(event)
    return out


# ---------------------------------------------------------------------------
# 表
# ---------------------------------------------------------------------------

def describe(values) -> dict:
    """Count, mean, median and spread of the finite values (sample SD; empty when fewer than two)."""
    values = np.array([v for v in values if not isinstance(v, str)], dtype=float)
    finite = values[np.isfinite(values)]
    nan = float("nan")
    return {"n": int(finite.size), "n_missing": int(values.size - finite.size), "mean": float(finite.mean()) if finite.size else nan,
            "median": float(np.median(finite)) if finite.size else nan, "sd": float(finite.std(ddof=1)) if finite.size > 1 else nan,
            "min": float(finite.min()) if finite.size else nan, "max": float(finite.max()) if finite.size else nan}


def write_csv(path: Path, rows: list[dict]) -> None:
    def text(value):
        if isinstance(value, (float, np.floating)):
            return "" if np.isnan(value) else f"{value:.10g}"
        return str(value)
    path.parent.mkdir(parents=True, exist_ok=True)
    fields = list(dict.fromkeys(key for row in rows for key in row))
    try:
        with path.open("w", encoding="utf-8-sig", newline="") as stream:
            if rows:
                writer = csv.DictWriter(stream, fieldnames=fields, restval="")
                writer.writeheader()
                writer.writerows({k: text(v) for k, v in row.items()} for row in rows)
        print(f"  表: {path}（{len(rows)} 行）")
    except OSError as error:
        print(f"  [保存できません] {path}: {error}")


PART_MEASURES = ["latency_s", "movement_s", "latency_peak_s", "latency_fixed_s", "peak_speed_mps"]
PART_TOLERANCE_MEASURES = ["arrival_s", "arrival_after_end_s", "within_limit"]
PART_ERROR_MEASURES = ["error_at_limit_m", "depth_at_limit_m", "lateral_at_limit_m", "error_min_m"]
PAIR_MEASURES = ["abs_latency_diff_s", "latency_diff_s", "overlap_of_either", "overlap_of_shorter"]
TRANSITION_MEASURES = ["still_before_s", "leader_duration_s"]
INCREASE_MEASURES = ["latency_s", "latency_peak_s", "latency_fixed_s"]


def build_tables(trials: list[Trial], results: dict, args) -> dict:
    tables = {name: [] for name in ("trials", "transitions", "parts", "pairs", "view_events")}
    for trial in trials:
        used = trial.kind != "practice" and not trial.superseded
        key = {"participant": trial.participant, "condition": trial.condition, "display": trial.display, "rate": trial.rate}
        result = results[trial.name]
        tables["trials"].append(dict(trial=trial.name, **key, session=trial.session, row=trial.row, block=trial.block, kind=trial.kind, attempt=trial.attempt,
                                     superseded=int(trial.superseded), used=int(used), valid=int(trial.valid), completed=int(trial.completed),
                                     recording=trial.meta.get("recording_id", ""), first=trial.meta.get("transition_first", ""), last=trial.meta.get("transition_last", ""),
                                     seed=trial.meta.get("transition_seed", ""), single_part=PARTS[trial.single_part] if trial.single_part >= 0 else "",
                                     transitions=len(result["transitions"]), transitions_completed=sum(r["completed"] for r in result["transitions"]),
                                     display_changed_during_trial=int(trial.display_changed), eyes_valid_share=float(trial.eyes_valid.mean()),
                                     median_frame_interval_ms=trial.median_dt * 1000, max_frame_interval_ms=trial.max_dt * 1000,
                                     follower_frames=int(trial.ft.size), follower_frames_dropped=trial.follower_frames_dropped, follower_clock_spread_ms=trial.clock_offset_spread * 1000))
        for name, target in (("transitions", "transitions"), ("parts", "parts"), ("pairs", "pairs"), ("events", "view_events")):
            for row in result[name]:
                tables[target].append(dict(key, used=int(used), **row))

    # Summary: one line per participant x condition x display x rate x part x view event x measure x tolerance, then the mean over participants.
    samples = defaultdict(list)

    def add(row, part, view, measure, tolerance, value):
        samples[(row["participant"], row["condition"], row["display"], row["rate"], part, view, measure, tolerance)].append(value)

    for row in tables["parts"]:
        if not row["used"] or not row["leader_moved"]:
            continue
        for part, view in ((row["part"], "ALL"), ("ALL", "ALL"), ("ALL", row["view_event"] or "unknown")):
            for measure in PART_MEASURES + PART_ERROR_MEASURES:
                add(row, part, view, measure, "", row[measure])
            for tolerance in args.tolerances:
                for measure in PART_TOLERANCE_MEASURES:
                    add(row, part, view, measure, tolerance, row[f"{measure}_{tolerance_key(tolerance)}"])
    for row in tables["transitions"]:
        if not row["used"]:
            continue
        for measure in TRANSITION_MEASURES:
            add(row, "ALL", "ALL", measure, "", row[measure])
        for tolerance in args.tolerances:
            add(row, "ALL", "ALL", "completion_s", tolerance, row[f"completion_s_{tolerance_key(tolerance)}"])
            add(row, "ALL", "ALL", "achieved", tolerance, row[f"achieved_{tolerance_key(tolerance)}"])
    for row in tables["pairs"]:
        if row["used"]:
            for measure in PAIR_MEASURES:
                add(row, f"{row['part_a']}-{row['part_b']}", "ALL", measure, "", row[measure])
                add(row, "ALL", "ALL", measure, "", row[measure])
    for row in tables["view_events"]:
        if row["used"]:
            for part in (row["part"], "ALL"):
                for measure in ("outside_s", "error_at_entry_m", "head_turn_after_deg"):
                    add(row, part, "reentry", measure, "", row[measure])
                for tolerance in args.tolerances:
                    add(row, part, "reentry", "reentry_to_tolerance_s", tolerance, row[f"reentry_to_tolerance_s_{tolerance_key(tolerance)}"])
    summary = []
    for (participant, condition, display, rate, part, view, measure, tolerance), values in sorted(samples.items(), key=lambda item: tuple(str(x) for x in item[0])):
        summary.append(dict(level="participant", participant=participant, condition=condition, display=display, rate=rate, part=part, view_event=view,
                            measure=measure, tolerance_m=tolerance, n_participants=1, **describe(values)))
    groups = defaultdict(list)
    for row in summary:
        groups[(row["condition"], row["display"], row["rate"], row["part"], row["view_event"], row["measure"], row["tolerance_m"])].append(row)
    for (condition, display, rate, part, view, measure, tolerance), rows in groups.items():
        means = describe([r["mean"] for r in rows])
        summary.append(dict(level="overall", participant="ALL", condition=condition, display=display, rate=rate, part=part, view_event=view, measure=measure, tolerance_m=tolerance,
                            n_participants=means["n"], n=sum(r["n"] for r in rows), n_missing=sum(r["n_missing"] for r in rows), mean=means["mean"], median=means["median"],
                            sd=means["sd"], min=means["min"], max=means["max"]))
    tables["summary"] = summary

    # Relative increase over the single-part trials: how much longer a part takes in a trial that shows several partner points
    # than in the trials that show that part alone (same participant, same part, same playback rate when there is one).
    centre = args.center
    lookup = {(r["participant"], r["condition"], r["display"], r["rate"], r["part"], r["measure"], r["tolerance_m"]): r
              for r in summary if r["level"] == "participant" and r["view_event"] == "ALL"}
    single_of = defaultdict(set)  # (participant, part) -> {(condition, display, rate)} of the trials that show that part alone
    own_of = {}                   # (participant, condition, display, rate) -> how many of the follower's own points those trials show
    several = set()
    for trial in trials:
        if trial.kind == "practice" or trial.superseded:
            continue
        key = (trial.condition, trial.display, trial.rate)
        if trial.single_part >= 0:
            single_of[(trial.participant, PARTS[trial.single_part])].add(key)
            own_of[(trial.participant,) + key] = trial.own_points
        else:
            several.add((trial.participant,) + key)
    increase = []
    for participant, condition, display, rate in sorted(several, key=str):
        for measure, tolerance in [(m, "") for m in INCREASE_MEASURES] + [("arrival_s", x) for x in args.tolerances]:
            for reference_own in sorted({own_of[(participant,) + key] for part in PARTS for key in single_of[(participant, part)]}):
                ratios = []
                for part in PARTS:
                    row = lookup.get((participant, condition, display, rate, part, measure, tolerance))
                    candidates = [key for key in single_of[(participant, part)] if own_of[(participant,) + key] == reference_own]
                    matched = [key for key in candidates if key[2] == rate]
                    pool = [lookup.get((participant,) + key + (part, measure, tolerance)) for key in (matched or candidates)]
                    pool = [r for r in pool if r and r["n"] > 0]
                    if not row or row["n"] == 0 or not pool:
                        continue
                    # Several reference conditions of the same part (unusual): their samples count alike.
                    reference = sum(r[centre] * r["n"] for r in pool) / sum(r["n"] for r in pool) if centre == "mean" else float(np.median([r[centre] for r in pool]))
                    value = (row[centre] - reference) / reference if reference > 0 else float("nan")
                    ratios.append(value)
                    increase.append(dict(participant=participant, condition=condition, display=display, rate=rate, part=part, measure=measure, tolerance_m=tolerance, centre=centre,
                                         n=row["n"], value=row[centre], reference_own_points=reference_own, reference_rate_matched=int(bool(matched)),
                                         reference_n=sum(r["n"] for r in pool), reference_value=reference, increase=value))
                if ratios:
                    increase.append(dict(participant=participant, condition=condition, display=display, rate=rate, part="ALL", measure=measure, tolerance_m=tolerance, centre=centre,
                                         n=len(ratios), value=float("nan"), reference_own_points=reference_own, reference_rate_matched="", reference_n="", reference_value=float("nan"),
                                         increase=float(np.nanmean(ratios)) if np.isfinite(ratios).any() else float("nan")))
    tables["single_part_increase"] = increase

    # Differences between two named conditions (--pair A:B): mean of A minus mean of B, per participant, pooled over displays and rates.
    contrasts = []
    for first, second in args.pairs:
        pooled = defaultdict(lambda: defaultdict(list))
        for row in tables["parts"]:
            if row["used"] and row["leader_moved"] and row["condition"] in (first, second):
                for measure in PART_MEASURES:
                    pooled[(row["participant"], measure, "")][row["condition"]].append(row[measure])
                for tolerance in args.tolerances:
                    for measure in ("arrival_s", "arrival_after_end_s"):
                        pooled[(row["participant"], measure, tolerance)][row["condition"]].append(row[f"{measure}_{tolerance_key(tolerance)}"])
        for row in tables["view_events"]:
            if row["used"] and row["condition"] in (first, second):
                for tolerance in args.tolerances:
                    pooled[(row["participant"], "reentry_to_tolerance_s", tolerance)][row["condition"]].append(row[f"reentry_to_tolerance_s_{tolerance_key(tolerance)}"])
        for (participant, measure, tolerance), by_condition in sorted(pooled.items(), key=str):
            a, b = describe(by_condition.get(first, [])), describe(by_condition.get(second, []))
            contrasts.append(dict(participant=participant, condition_a=first, condition_b=second, measure=measure, tolerance_m=tolerance, n_a=a["n"], mean_a=a["mean"],
                                  n_b=b["n"], mean_b=b["mean"], difference=a["mean"] - b["mean"]))
    tables["contrasts"] = contrasts
    return tables


def interpretation_warnings(trials: list[Trial], tables: dict, args) -> list[str]:
    notes = []
    rows = tables["trials"]
    for label, test in (("練習の試行", lambda r: r["kind"] == "practice"), ("やり直された回", lambda r: r["superseded"]), ("無効な試行（集計に入っている）", lambda r: r["used"] and not r["valid"]),
                        ("終わりまで再生されなかった試行（集計に入っている）", lambda r: r["used"] and r["transitions_completed"] < r["transitions"]),
                        ("再生の途中で表示を変えた試行", lambda r: r["display_changed_during_trial"]), ("系列を使わずに行った試行（条件の名前が無い）", lambda r: not r["session"])):
        count = sum(1 for r in rows if test(r))
        if count:
            notes.append(f"{label}：{count} 本。")
    moved = [r for r in tables["parts"] if r["used"] and r["leader_moved"]]
    for status, label in (("not_found", "動き出しが見つからなかった"), ("moving_at_leader_onset", "相手の動き出しの時点で、すでに動いていた（動き出しを決められない）")):
        count = sum(1 for r in moved if r["onset_status"] == status)
        if count:
            notes.append(f"{label}部位×移行：{count} / {len(moved)} 件。動き出しの遅れは空にしてあり、平均に入っていません。")
    censored = sum(1 for r in moved if r["end_censored"] == 1)
    if censored:
        notes.append(f"次の移行が始まるまで動き続けていた部位×移行：{censored} 件。動いていた時間は、次の移行の動き出しで切ってあります。")
    unknown = sum(1 for r in moved if r["view_event"] == "unknown")
    if unknown:
        notes.append(f"目の記録が欠けていて、視野の内外を決められなかった部位×移行：{unknown} 件。")
    spread = [r["follower_clock_spread_ms"] for r in rows if np.isfinite(r["follower_clock_spread_ms"])]
    if spread and args.follower_time == "tp":
        notes.append(f"フォロワーのフレームの時刻は、装置のタイムスタンプを受信時刻の中央値でセッションの時刻に合わせたものです。受信時刻とのずれの幅（95%）は、試行の最大で {max(spread):.1f} ms。")
    notes.append("相手の点は、録画した演者の骨格から計算した位置です。体格が違うと、同じ姿勢でも誤差は 0 にならず、小さい許容範囲には到達しないことがあります（error_min_m を見てください）。")
    notes.append("許容範囲・保持・制限の時間・補助の基準の割合は、引数の値です（parameters.json）。値を変えて出し直せます。")
    if not tables["single_part_increase"]:
        notes.append("1 点だけを示す試行に対する延びの割合は出ていません（相手の 1 点だけを示す試行と、複数の点を示す試行の両方が要ります）。")
    return notes


# ---------------------------------------------------------------------------
# 図（文字は英語。analysis/README.md の方針と同じ）
# ---------------------------------------------------------------------------

LIGHT = {"surface": "#fcfcfb", "ink": "#0b0b0b", "ink2": "#52514e", "muted": "#898781", "grid": "#e1e0d9", "axis": "#c3c2b7",
         "series": ["#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4"]}
DARK = {"surface": "#1a1a19", "ink": "#f0efec", "ink2": "#c3c2b7", "muted": "#898781", "grid": "#2c2c2a", "axis": "#383835",
        "series": ["#3987e5", "#d95926", "#199e70", "#c98500", "#d55181"]}


def figures(tables: dict, out: Path, args) -> None:
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    palette = DARK if args.dark else LIGHT
    plt.rcParams.update({"figure.facecolor": palette["surface"], "axes.facecolor": palette["surface"], "savefig.facecolor": palette["surface"],
                         "font.family": "sans-serif", "font.sans-serif": ["Segoe UI", "DejaVu Sans", "sans-serif"], "font.size": 9,
                         "text.color": palette["ink"], "axes.labelcolor": palette["ink2"], "axes.edgecolor": palette["axis"], "axes.linewidth": .8,
                         "axes.titlesize": 10, "axes.titleweight": "semibold", "axes.titlecolor": palette["ink"], "axes.titlelocation": "left",
                         "axes.spines.top": False, "axes.spines.right": False, "xtick.color": palette["muted"], "ytick.color": palette["muted"],
                         "xtick.labelcolor": palette["ink2"], "ytick.labelcolor": palette["ink2"], "xtick.major.size": 0, "ytick.major.size": 0,
                         "grid.color": palette["grid"], "grid.linewidth": .6, "grid.linestyle": "-", "legend.frameon": False, "legend.fontsize": 9, "figure.dpi": 140})
    primary = args.primary_tolerance
    summary = tables["summary"]
    conditions = list(dict.fromkeys((r["condition"], r["display"], r["rate"]) for r in summary if r["level"] == "overall"))
    several_rates = len({c[2] for c in conditions}) > 1

    def name(condition):
        text = condition[0] if condition[0] != "(none)" else condition[1]
        return f"{text}\nx{condition[2]:g}" if several_rates else text

    def pick(level, condition, measure, tolerance="", part="ALL", view="ALL"):
        return [r for r in summary if r["level"] == level and (r["condition"], r["display"], r["rate"]) == condition and r["measure"] == measure
                and r["tolerance_m"] == tolerance and r["part"] == part and r["view_event"] == view and np.isfinite(r["mean"])]

    def series(axis, measures, labels, tolerance="", view=None, scale=1.0):
        """One group per condition; inside a group one colour per series. Small marks: each participant. Large marks: mean of participants."""
        for k, (measure, label) in enumerate(zip(measures, labels)):
            offset = (k - (len(measures) - 1) / 2) * .7 / max(len(measures), 1)
            for x, condition in enumerate(conditions):
                selected_view = view[k] if view else "ALL"
                people = pick("participant", condition, measure, tolerance, view=selected_view)
                axis.plot([x + offset] * len(people), [r["mean"] * scale for r in people], "o", ms=3.5, color=palette["series"][k], alpha=.45, mec="none")
                overall = pick("overall", condition, measure, tolerance, view=selected_view)
                axis.plot([x + offset] * len(overall), [r["mean"] * scale for r in overall], "o", ms=8, color=palette["series"][k], mec=palette["surface"], mew=1.5,
                          label=label if len(measures) > 1 else None)
        axis.set_xticks(range(len(conditions)), [name(c) for c in conditions])
        axis.set_xlim(-.6, len(conditions) - .4)
        slant(axis)

    def slant(axis):
        """Long condition names are set at an angle so that neighbours do not run into each other."""
        labels = axis.get_xticklabels()
        if len(labels) > 2 and max(len(label.get_text()) for label in labels) > 10:
            for label in labels:
                label.set_rotation(20)
                label.set_ha("right")

    def finish(fig, axes, file_name, handles_from=None):
        if handles_from is not None:
            handles, labels = handles_from.get_legend_handles_labels()
            unique = dict(zip(labels, handles))
            if unique:
                fig.legend(unique.values(), unique.keys(), loc="upper left", bbox_to_anchor=(.01, 1.0), ncol=min(len(unique), 5), handlelength=1.4, columnspacing=1.4)
        for axis in np.ravel(axes):
            axis.grid(axis="y")
            axis.set_axisbelow(True)
        path = out / file_name
        try:
            fig.savefig(path, bbox_inches="tight")
            print(f"  図: {path}")
        except OSError as error:
            print(f"  [保存できません] {path}: {error}")
        finally:
            plt.close(fig)

    if not conditions:
        return
    width = max(6.0, 1.5 * len(conditions) + 2)
    note = "large: mean of participants, small: each participant"

    # fig1: onset latency under the three onset criteria.
    fig, axis = plt.subplots(figsize=(width, 3.9))
    series(axis, ["latency_s", "latency_peak_s", "latency_fixed_s"], ["same threshold as the leader's detection", f"{args.peak_fraction:.0%} of peak speed", f"{args.fixed_factor:g} x the threshold"])
    axis.set_ylabel("Onset latency (s)")
    fig.suptitle(f"Onset latency against the leader's same part, three onset criteria ({note})", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
    finish(fig, [axis], "fig1_onset_latency.png", axis)

    # fig2: relative increase over the single-part trials, for the onset latency and for the arrival time.
    rows = [r for r in tables["single_part_increase"] if r["part"] == "ALL" and np.isfinite(r["increase"])]
    if rows:
        keys = list(dict.fromkeys((r["condition"], r["display"], r["rate"]) for r in rows))
        references = list(dict.fromkeys(r["reference_own_points"] for r in rows))
        fig, axes = plt.subplots(1, 2, figsize=(max(9.0, 2.4 * len(keys) + 3), 3.9), sharey=True)
        for axis, (measure, tolerance, title) in zip(axes, (("latency_s", "", "Onset latency"), ("arrival_s", primary, f"Arrival time (within {primary:g} m)"))):
            for k, reference in enumerate(references):
                offset = (k - (len(references) - 1) / 2) * .7 / max(len(references), 1)
                for x, key in enumerate(keys):
                    values = [r["increase"] * 100 for r in rows if (r["condition"], r["display"], r["rate"]) == key and r["measure"] == measure and r["tolerance_m"] == tolerance and r["reference_own_points"] == reference]
                    axis.plot([x + offset] * len(values), values, "o", ms=3.5, color=palette["series"][k % 5], alpha=.45, mec="none")
                    if values:
                        axis.plot([x + offset], [float(np.mean(values))], "o", ms=8, color=palette["series"][k % 5], mec=palette["surface"], mew=1.5, label=f"reference trials show {reference} own point(s)")
            axis.axhline(0, color=palette["axis"], lw=.8)
            axis.set_xticks(range(len(keys)), [(f"{k[0]}\nx{k[2]:g}" if several_rates else k[0]) for k in keys])
            axis.set_xlim(-.6, len(keys) - .4)
            slant(axis)
            axis.set_title(title)
        axes[0].set_ylabel("Increase over the single-part trials (%)")
        fig.suptitle(f"Increase over the trials that show one partner point, mean over parts ({note})", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, axes, "fig2_single_part_increase.png", axes[0])

    # fig3: completion time and share of transitions achieved within the time limit.
    fig, axes = plt.subplots(1, 2, figsize=(max(9.0, 2.4 * len(conditions) + 3), 3.9))
    series(axes[0], ["completion_s"], [""], tolerance=primary)
    axes[0].set_ylabel("Completion time (s)")
    axes[0].set_ylim(bottom=0)
    axes[0].set_title(f"All moved parts within {primary:g} m, held {args.dwell:g} s")
    series(axes[1], ["achieved"], [""], tolerance=primary, scale=100)
    axes[1].set_ylabel("Transitions achieved (%)")
    axes[1].set_ylim(-5, 105)
    axes[1].set_title(f"Completed within {args.time_limit:g} s after the leader stopped")
    fig.suptitle(f"Completion of transitions by condition ({note})", x=.01, y=1.06, ha="left", fontsize=11, fontweight="semibold")
    finish(fig, axes, "fig3_completion.png")

    # fig4: parts whose partner point came back into view against parts whose partner point stayed in view.
    if any(r["view_event"] in ("reentry", "inside") for r in summary):
        fig, axes = plt.subplots(1, 3, figsize=(max(12.0, 3.2 * len(conditions) + 3), 3.9))
        # The comparison is read mainly from the arrival counted from the leader's end; the one counted from its onset is shown beside it.
        for axis, (measure, title) in zip(axes, (("arrival_after_end_s", "Arrival, from the leader's end (s) - main"), ("arrival_s", "Arrival, from the leader's onset (s)"))):
            series(axis, [measure, measure], ["came back into view", "stayed in view"], tolerance=primary, view=["reentry", "inside"])
            axis.set_title(title)
        series(axes[2], ["reentry_to_tolerance_s"], [""], tolerance=primary, view=["reentry"])
        axes[2].set_title("From re-entry to within tolerance (s)")
        fig.suptitle(f"Parts by what the partner's point did in the view, tolerance {primary:g} m ({note})", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, axes, "fig4_view_events.png", axes[0])

    # fig5: the parts the leader moved together: difference of latencies and overlap of movements.
    if any(r["measure"] == "abs_latency_diff_s" for r in summary):
        fig, axes = plt.subplots(1, 2, figsize=(max(9.0, 2.4 * len(conditions) + 3), 3.9))
        series(axes[0], ["abs_latency_diff_s"], [""])
        axes[0].set_ylabel("Difference of onset latencies, absolute (s)")
        axes[0].set_ylim(bottom=0)
        axes[0].set_title("Between two parts, each against the leader's same part")
        series(axes[1], ["overlap_of_either", "overlap_of_shorter"], ["share of the time either part moved", "share of the shorter movement"])
        axes[1].set_ylabel("Overlap of the two movements")
        axes[1].set_ylim(-.05, 1.05)
        fig.suptitle(f"Parts moved together ({note})", x=.01, y=1.12, ha="left", fontsize=11, fontweight="semibold")
        finish(fig, axes, "fig5_part_pairs.png", axes[1])


# ---------------------------------------------------------------------------
# 入口
# ---------------------------------------------------------------------------

def pad(text: str, width: int) -> str:
    """Left-justify to a terminal column width; full-width characters count as two columns."""
    shown = sum(2 if unicodedata.east_asian_width(c) in "FW" else 1 for c in text)
    return text + " " * max(1, width - shown)


def default_logs() -> str:
    return os.path.join(os.environ.get("USERPROFILE", os.path.expanduser("~")), "AppData", "LocalLow", "DefaultCompany", "FullBodyFollow", "trials")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--logs", default=default_logs(), help="trials/ のフォルダ、その親、または試行のフォルダ 1 つ")
    parser.add_argument("--out", default=str(Path(__file__).resolve().parent / "out" / "transitions"), help="出力先")
    parser.add_argument("--include-synthetic", action="store_true", help="合成入力（モック）の試行も含める")
    parser.add_argument("--only-valid", action="store_true", help="trial_valid かつ completed の試行だけを使う")
    parser.add_argument("--participant", action="append", help="この参加者の番号だけを使う（繰り返し指定できる）")
    parser.add_argument("--session", action="append", help="この実施（session_id）の試行だけを使う（繰り返し指定できる）")
    parser.add_argument("--tolerance", default="0.05,0.10,0.15", help="到達の許容範囲（m）。コンマで区切って複数")
    parser.add_argument("--primary-tolerance", type=float, default=.10, help="図と、画面の表に使う許容範囲（m）。--tolerance の中の値")
    parser.add_argument("--dwell", type=float, default=.3, help="許容範囲に入ってから、とどまる秒数")
    parser.add_argument("--time-limit", type=float, default=2.0, help="達成の判定の制限の時間：相手の動き終わりからの秒数")
    parser.add_argument("--peak-fraction", type=float, default=.10, help="補助の基準 1：速さのピークに対する割合")
    parser.add_argument("--fixed-factor", type=float, default=2.0, help="補助の基準 2：主の基準のしきい値に掛ける倍数")
    parser.add_argument("--view-rule", choices=("both-out", "any-out"), default="both-out", help="視野の外とする条件：both-out＝両目とも外（既定）、any-out＝どちらかの目で外")
    parser.add_argument("--follower-time", choices=("tp", "recv"), default="tp", help="フォロワーのフレームの時刻：tp＝装置のタイムスタンプを受信時刻の中央値で合わせる（既定）、recv＝受信時刻")
    parser.add_argument("--center", choices=("mean", "median"), default="mean", help="1 点だけを示す試行に対する延びの割合に使う代表値")
    parser.add_argument("--pair", action="append", default=[], help="A:B の形。条件 A と条件 B の差（A − B）を contrasts.csv に出す（繰り返し指定できる）")
    parser.add_argument("--window-s", type=float, default=1.0, help="視野に戻った時刻の前後で、頭の回転を数える長さ（秒）")
    parser.add_argument("--min-sight-distance", type=float, default=.1, help="目の中点から目標までがこれより近いと、奥行きの成分を出さない（m）")
    parser.add_argument("--dark", action="store_true", help="暗い背景の図")
    parser.add_argument("--no-figures", action="store_true", help="図を出さない")
    return parser


def main(argv=None) -> int:
    args = build_parser().parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")
    args.tolerances = sorted({float(x) for x in args.tolerance.split(",") if x.strip()})
    if not any(abs(args.primary_tolerance - x) < 1e-9 for x in args.tolerances):
        raise SystemExit(f"--primary-tolerance {args.primary_tolerance} が --tolerance {args.tolerance} の中にありません。")
    args.primary_tolerance = next(x for x in args.tolerances if abs(args.primary_tolerance - x) < 1e-9)
    args.pairs = []
    for text in args.pair:
        if text.count(":") != 1:
            raise SystemExit(f"--pair は A:B の形で指定します：{text}")
        args.pairs.append(tuple(text.split(":")))
    trials, skipped = [], []
    for folder in find_trials(Path(args.logs)):
        try:
            meta = json.loads((folder / "meta.json").read_text(encoding="utf-8-sig"))
            if meta.get("kind") != "trial":
                continue
            if meta.get("playback_mode") != "transitions":
                skipped.append((folder.name, "移行の再生の試行ではない"))
                continue
            if meta.get("input_source") != "Rebocap" and not args.include_synthetic:
                skipped.append((folder.name, "合成入力（--include-synthetic で含められる）"))
                continue
            if args.only_valid and not (meta.get("trial_valid") and meta.get("completed")):
                skipped.append((folder.name, "無効または未完了"))
                continue
            if args.participant and (meta.get("participant_id") or "(none)") not in args.participant:
                continue
            if args.session and (meta.get("session_id") or "") not in args.session:
                continue
            trials.append(Trial(folder, args.follower_time))
        except (ValueError, KeyError, OSError) as error:
            skipped.append((folder.name, str(error)))
    print(f"ログ：{args.logs}")
    for name, reason in skipped:
        print(f"  [読み飛ばし] {name}：{reason}")
    if not trials:
        print("解析できる試行がありません。")
        return 1
    # An attempt is superseded when the same row of the same session was run again later.
    latest = defaultdict(int)
    for trial in trials:
        if trial.session:
            latest[(trial.session, trial.row)] = max(latest[(trial.session, trial.row)], trial.attempt)
    for trial in trials:
        trial.superseded = bool(trial.session) and trial.attempt < latest[(trial.session, trial.row)]
    print(f"試行 {len(trials)} 本、参加者 {len({t.participant for t in trials})} 名")
    results = {trial.name: analyse_trial(trial, args) for trial in trials}
    tables = build_tables(trials, results, args)
    out = Path(args.out)
    for name in ("trials", "transitions", "parts", "pairs", "view_events", "summary", "single_part_increase", "contrasts"):
        write_csv(out / f"{name}.csv", tables[name])
    parameters = {k: v for k, v in vars(args).items() if k not in ("pairs",)}
    parameters.update(trials=[t.name for t in trials], detection={t.name: t.detection for t in trials})
    (out / "parameters.json").write_text(json.dumps(parameters, indent=2, ensure_ascii=False), encoding="utf-8")
    if not args.no_figures:
        figures(tables, out, args)

    primary = args.primary_tolerance
    print(f"\n条件ごとの要約（参加者の平均。許容範囲 {primary:g} m、保持 {args.dwell:g} s、制限の時間は相手の動き終わりから {args.time_limit:g} s）")
    widths = (26, 24, 6, 8, 16, 12, 12, 12)
    print("  " + "".join(pad(text, width) for text, width in zip(("条件", "表示", "倍率", "参加者", "動き出しの遅れ s", "到達 s", "完了 s", "達成の率"), widths)))
    overall = [r for r in tables["summary"] if r["level"] == "overall" and r["part"] == "ALL" and r["view_event"] == "ALL"]
    for condition, display, rate in dict.fromkeys((r["condition"], r["display"], r["rate"]) for r in overall):
        def value(measure, tolerance=""):
            found = [r for r in overall if (r["condition"], r["display"], r["rate"], r["measure"], r["tolerance_m"]) == (condition, display, rate, measure, tolerance)]
            return f"{found[0]['mean']:.3f}" if found and np.isfinite(found[0]["mean"]) else "—"
        people = max((r["n_participants"] for r in overall if (r["condition"], r["display"], r["rate"]) == (condition, display, rate)), default=0)
        cells = (condition, display, f"{rate:g}", str(people), value("latency_s"), value("arrival_s", primary), value("completion_s", primary), value("achieved", primary))
        print("  " + "".join(pad(text, width) for text, width in zip(cells, widths)))
    rows = [r for r in tables["single_part_increase"] if r["part"] == "ALL" and r["measure"] in ("latency_s", "arrival_s") and r["tolerance_m"] in ("", primary)]
    if rows:
        print("\n相手の 1 点だけを示す試行に対する延びの割合（部位の平均）")
        for r in rows:
            print(f"  {r['participant']}  {r['condition']}（{r['display']}、倍率 {r['rate']:g}）  {r['measure']}  基準は自分の側 {r['reference_own_points']} 点の試行：{r['increase'] * 100:+.1f}%")
    views = [r for r in tables["summary"] if r["level"] == "overall" and r["part"] == "ALL" and r["view_event"] in ("reentry", "inside")
             and r["measure"] == "arrival_after_end_s" and r["tolerance_m"] == primary and np.isfinite(r["mean"])]
    if any(r["view_event"] == "reentry" for r in views):
        print("\n相手の動き終わりから到達までの時間（相手の点が視野に戻った部位と、視野にとどまった部位。参加者の平均）")
        for r in views:
            print(f"  {r['condition']}（{r['display']}、倍率 {r['rate']:g}）  {'視野に戻った' if r['view_event'] == 'reentry' else '視野にとどまった'}：{r['mean']:.3f} s（{r['n']} 件）")
    print("\n解釈の注意")
    for note in interpretation_warnings(trials, tables, args):
        print("  - " + note)
    return 0


if __name__ == "__main__":
    sys.exit(main())
