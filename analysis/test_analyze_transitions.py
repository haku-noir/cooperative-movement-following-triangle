#!/usr/bin/env python3
"""analyze_transitions.py の計算を、答えが分かっている合成ログで確かめる。

    python analysis/test_analyze_transitions.py

アプリと同じ形式のログ（meta.json・transitions.csv・leader_transitions.json・render_frames.csv・rebocap_frames.csv・events.csv）を
一時フォルダに作り、解析の出力を期待値と比べる。人の測定データは使わない。
"""
import csv
import json
import math
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import analyze_transitions as at  # noqa: E402

PARTS = at.PARTS
POINTS = PARTS + [f"mid_{PARTS[a]}_{PARTS[b]}" for a in range(5) for b in range(a + 1, 5)]
EYE = np.array([0.0, 1.6, 0.0])
BASE = np.array([[0.0, 1.6, 0.0], [-0.3, 1.2, 0.5], [0.3, 1.2, 0.5], [-0.1, 0.08, 0.0], [0.1, 0.08, 0.0]])
RENDER_HZ, FRAME_HZ, START = 100.0, 60.0, 10.0
THRESHOLD, WINDOW, MIN_MOVE, MIN_HOLD = 0.05, 0.1, 0.1, 0.5
LHAND, RHAND = 1, 2


def minimum_jerk(s):
    s = min(max(s, 0.0), 1.0)
    return s * s * s * (10 + s * (-15 + 6 * s))


def crossings(distance, duration):
    """When the windowed speed of a minimum-jerk move of `distance` over `duration` first reaches the threshold and last stays at it,
    measured from the start of the move. Found on a 0.1 ms grid from the move itself, without the analysis code."""
    def speed(t):
        return distance * abs(minimum_jerk((t + WINDOW / 2) / duration) - minimum_jerk((t - WINDOW / 2) / duration)) / WINDOW
    grid = np.arange(-WINDOW, duration + WINDOW, 1e-4)
    above = np.array([speed(t) >= THRESHOLD for t in grid])
    return float(grid[np.argmax(above)]), float(grid[len(above) - 1 - np.argmax(above[::-1])])


class Scenario:
    """One trial: holds and transitions of the leader on a recording time axis, mapped to session time, and a follower that copies
    each move of each part after its own delay. Everything the analysis should find is known here."""

    def __init__(self, holds, final_hold, moves, hold_points, rate=1.0, follower_offset=None):
        # moves[k] = {part: (recording time the move starts, duration, displacement, follower delay or None)}
        self.holds, self.final_hold, self.moves, self.points, self.rate = holds, final_hold, moves, hold_points, rate
        self.offset = np.zeros((5, 3)) if follower_offset is None else np.asarray(follower_offset, float)
        self.starts = [START]
        for k in range(len(holds)):
            self.starts.append(self.starts[k] + holds[k] + (hold_points[k + 1] - hold_points[k]) / rate)
        self.end = self.starts[-1] + final_hold

    def session(self, k, recording_time):
        return self.starts[k] + self.holds[k] + (recording_time - self.points[k]) / self.rate

    def shown(self, time):
        """(recording time, transition number from 1, phase) at a session time."""
        n = len(self.holds)
        if time >= self.starts[n]:
            return self.points[n], n, 2
        k = max(i for i in range(n) if time >= self.starts[i])
        resume = self.starts[k] + self.holds[k]
        return (self.points[k], k + 1, 0) if time < resume else (min(self.points[k] + (time - resume) * self.rate, self.points[k + 1]), k + 1, 1)

    def leader(self, recording_time):
        position = BASE.copy()
        for move in self.moves:
            for part, (begin, duration, displacement, _) in move.items():
                position[part] += np.asarray(displacement) * minimum_jerk((recording_time - begin) / duration)
        return position

    def follower(self, time):
        position = BASE + self.offset
        for k, move in enumerate(self.moves):
            for part, (begin, duration, displacement, delay) in move.items():
                if delay is not None:
                    position[part] += np.asarray(displacement) * minimum_jerk((time - self.session(k, begin) - delay) / (duration / self.rate))
        return position


def render_header():
    h = ["time_s", "hmd_valid", "hmd_x", "hmd_y", "hmd_z", "hmd_qx", "hmd_qy", "hmd_qz", "hmd_qw", "playback_time_s"]
    h += [f"{side}_{part}_{axis}" for side in ("other", "self") for part in PARTS for axis in "xyz"]
    h += ["source_frame_index", "head_delta_x", "head_delta_y", "head_delta_z", "head_delta_m", "display_state_id", "self_shown", "other_shown", "eyes_valid"]
    h += [f"{eye}_{kind}_m{r}{c}" for eye in ("left", "right") for kind in ("view", "proj") for r in range(4) for c in range(4)]
    h += [f"{eye}_in_{side}_{point}" for eye in ("left", "right") for side in ("other", "self") for point in POINTS]
    h += ["rebocap_head_qx", "rebocap_head_qy", "rebocap_head_qz", "rebocap_head_qw", "head_yaw_delta_deg", "head_angle_delta_deg"]
    return h + ["playback_rec_time_s", "transition_index", "transition_phase"]


def side(vertices):
    return {"enabled": True, "vertices": [j in vertices for j in range(5)], "edges": [False] * 10, "midpoints": [False] * 10, "midlines": [False] * 5}


def write_trial(root, name, scenario, *, participant="P01", condition="five", display="points", other=range(5), session="P01_S1", row=1, kind="main", attempt=1,
                valid=True, source="Rebocap", outside=None, outside_left=None, head_yaw=None, eyes_from=None, clock_offset=3.25):
    """outside(time) -> set of part indices whose partner point is out of both eyes' view at that time; outside_left(time) -> out of the left eye's view only."""
    folder = Path(root) / "trials" / name
    folder.mkdir(parents=True)
    n = len(scenario.holds)
    meta = {"kind": "trial", "participant_id": participant, "trial_index": row, "input_source": source, "trial_valid": valid, "completed": True, "invalid_reason": [],
            "recording_id": "REC", "app_version": "1.4.0", "playback_mode": "transitions", "playback_rate": scenario.rate, "playback_start_session_s": START,
            "transition_first": 1, "transition_last": n, "transition_seed": 5, "session_id": session, "sequence_row": row, "sequence_block": 1, "sequence_kind": kind,
            "condition": condition, "display_name": display, "attempt": attempt, "settings": {"display": {"self": side(range(5)), "other": side(set(other)), "linked": False, "revision": 0}}}
    (folder / "meta.json").write_text(json.dumps(meta), encoding="utf-8")
    (folder / "events.csv").write_text("time_s,type,data_json\n", encoding="utf-8")
    # Detection settings as the app writes single-precision values.
    detection = {"speedThreshold": 0.05000000074505806, "speedWindowSeconds": 0.10000000149011612, "minMoveSeconds": 0.10000000149011612, "minHoldSeconds": 0.5}
    (folder / "leader_transitions.json").write_text(json.dumps({"format": "fullbodyfollow-transitions", "version": 1, "detection": detection}), encoding="utf-8")

    # transitions.csv: the recording times a check of the recording would have found, and their session times by the formula.
    columns = ["order", "transition_index", "rate", "hold_s", "hold_start_s", "resume_s", "leader_onset_s", "leader_end_s", "next_hold_start_s",
               "rec_start_s", "rec_onset_s", "rec_end_s", "rec_next_hold_s"]
    for part in PARTS:
        columns += [f"{part}_moved", f"{part}_rec_onset_s", f"{part}_rec_end_s", f"{part}_onset_s", f"{part}_end_s"]
    columns.append("completed")
    found = []
    with (folder / "transitions.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(columns)
        for k, move in enumerate(scenario.moves):
            times = {}
            for part, (begin, duration, displacement, _) in move.items():
                rise, fall = crossings(float(np.linalg.norm(displacement)), duration)
                # The first recording frame (60 a second) at or after the crossing, and the frame after the last one above the threshold.
                times[part] = (math.ceil((begin + rise) * FRAME_HZ - 1e-9) / FRAME_HZ, (math.floor((begin + fall) * FRAME_HZ + 1e-9) + 1) / FRAME_HZ)
            onset, end = min(v[0] for v in times.values()), max(v[1] for v in times.values())
            found.append({"onset": onset, "end": end, "parts": times})
            line = [k, k + 1, scenario.rate, scenario.holds[k], scenario.starts[k], scenario.starts[k] + scenario.holds[k], scenario.session(k, onset), scenario.session(k, end),
                    scenario.starts[k + 1], scenario.points[k], onset, end, scenario.points[k + 1]]
            for j in range(5):
                line += [1, times[j][0], times[j][1], scenario.session(k, times[j][0]), scenario.session(k, times[j][1])] if j in times else [0, "NaN", "NaN", "NaN", "NaN"]
            writer.writerow([repr(float(x)) if isinstance(x, float) else x for x in line] + [1])

    header = render_header()
    with (folder / "render_frames.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(header)
        for i in range(-50, int(round((scenario.end - START) * RENDER_HZ))):  # half a second before the partner appears
            time = START + i / RENDER_HZ
            shown = i >= 0
            recording_time, index, phase = scenario.shown(time) if shown else (float("nan"), -1, -1)
            yaw = head_yaw(time) if head_yaw else 0.0
            row = dict.fromkeys(header, 0)
            row.update(time_s=repr(time), hmd_valid=1, hmd_x=EYE[0], hmd_y=EYE[1], hmd_z=EYE[2], hmd_qy=repr(math.sin(math.radians(yaw) / 2)), hmd_qw=repr(math.cos(math.radians(yaw) / 2)),
                       playback_time_s=repr(recording_time - scenario.points[0]) if shown else 0, self_shown=1, other_shown=int(shown),
                       eyes_valid=int(eyes_from is None or time >= eyes_from), rebocap_head_qw=1,
                       playback_rec_time_s=repr(recording_time) if shown else "NaN", transition_index=index, transition_phase=phase)
            for label, positions in (("other", scenario.leader(recording_time) if shown else BASE), ("self", scenario.follower(time))):
                for part, point in zip(PARTS, positions):
                    for axis, value in zip("xyz", point):
                        row[f"{label}_{part}_{axis}"] = repr(float(value))
            hidden = outside(time) if outside else set()
            hidden_left = outside_left(time) if outside_left else set()
            for eye, shift in (("left", -0.03), ("right", 0.03)):
                position = EYE + [shift, 0, 0]
                for index_m, value in enumerate([1, 0, 0, -position[0], 0, 1, 0, -position[1], 0, 0, -1, position[2], 0, 0, 0, 1]):
                    row[f"{eye}_view_m{index_m // 4}{index_m % 4}"] = repr(float(value))
                for j, part in enumerate(PARTS):
                    row[f"{eye}_in_other_{part}"] = int(j in (LHAND, RHAND) and j not in hidden and not (eye == "left" and j in hidden_left))
            writer.writerow([row[c] for c in header])

    frame_columns = ["frame_index", "recv_time_s", "tp_ms", "static_index", "trans_x", "trans_y", "trans_z"] + [f"q{j}_{c}" for j in range(24) for c in "abcd"]
    frame_columns += [f"{part}_{axis}" for part in PARTS for axis in "xyz"] + ["callback_thread_id"]
    jitter = [0.0, 0.002, -0.001, 0.0, 0.001, 0.0, -0.002, 0.0, 0.0015, 0.0, -0.0015, 0.0, 0.0]
    with (folder / "rebocap_frames.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(frame_columns)
        first = int((START - 4) * 1000)
        for m in range(int((scenario.end - START + 4.2) * FRAME_HZ)):
            stamp = 1_700_000_000_000 + first + round(1000 * m / FRAME_HZ)
            time = (stamp - 1_700_000_000_000) / 1000.0          # the true session time of this frame
            received = time + jitter[m % len(jitter)]            # receive times scatter around it
            device = stamp - int(clock_offset * 1000)            # the device clock is offset from the session clock
            position = scenario.follower(time)
            writer.writerow([m, repr(received), device, 0, 0, 1, 0] + [0] * 96 + [repr(float(x)) for x in position.ravel()] + [1])
    return folder, found


def run(root, *extra):
    out = Path(root) / "out"
    code = at.main(["--logs", str(root), "--out", str(out), "--no-figures", *extra])
    def table(name):
        with (out / f"{name}.csv").open(encoding="utf-8-sig", newline="") as stream:
            return list(csv.DictReader(stream))
    return code, {name: table(name) for name in ("trials", "transitions", "parts", "pairs", "view_events", "summary", "single_part_increase", "contrasts")}


def number(row, name):
    return float(row[name]) if row[name] != "" else float("nan")


def one(rows, **where):
    found = [r for r in rows if all(str(r[k]) == str(v) for k, v in where.items())]
    assert len(found) == 1, f"{len(found)} rows match {where}"
    return found[0]


# A right-hand move of 0.30 m in 1.0 s that starts 0.4 s after the hold point, then (second transition) both hands.
RIGHT, UP = (0.3, 0.0, 0.0), (0.0, 0.25, 0.0)


def two_transitions(delay_right=0.30, delay_left=0.45, delay_first=0.30, rate=1.0, offset=None):
    return Scenario(holds=[1.5, 2.0], final_hold=3.0, hold_points=[1.0, 3.2, 5.6], rate=rate, follower_offset=offset,
                    moves=[{RHAND: (1.4, 1.0, RIGHT, delay_first)}, {RHAND: (3.6, 1.0, UP, delay_right), LHAND: (3.6, 1.0, UP, delay_left)}])


class PureFunctions(unittest.TestCase):
    def test_windowed_speed_is_displacement_over_the_window(self):
        t = np.arange(0, 1 + 1e-9, 1 / 60)
        p = np.stack([t * t, 0 * t, 0 * t], axis=1)
        speed = at.windowed_speed(t, p, 0.1)
        self.assertAlmostEqual(speed[30], 2 * t[30], places=6)   # x = t^2: mean speed over a centred window is 2t
        self.assertAlmostEqual(speed[0], 0.05, places=6)          # the first sample has only the half window after it
        self.assertAlmostEqual(speed[60], 1.95, places=6)
        # Timestamps in whole milliseconds: 2.050 and 2.150 belong to the window of 2.100.
        grid = np.array([2.0, 2.017, 2.033, 2.05, 2.067, 2.083, 2.1, 2.117, 2.133, 2.15, 2.167])
        q = np.stack([np.arange(11.0) ** 2, np.zeros(11), np.zeros(11)], axis=1)
        self.assertAlmostEqual(at.windowed_speed(grid, q, 0.1)[6], (81 - 9) / 0.1, places=6)

    def test_runs_need_their_minimum_duration(self):
        t = np.arange(0, 1, 0.01)
        speed = np.zeros(100)
        speed[10:15] = 1   # 0.04 s from first to last sample: too short
        speed[30:41] = 1   # 0.10 s: long enough, on the limit
        speed[60:80] = 1
        self.assertEqual(at.runs_above(t, speed, 0.5, 0.1), [(30, 40), (60, 79)])
        self.assertEqual(at.runs_above(t, speed, 0.5, 0.03), [(10, 14), (30, 40), (60, 79)])

    def test_movement_starts_after_the_origin_and_joins_runs_within_the_hold_limit(self):
        t = np.arange(0, 10, 0.1)
        runs = [(5, 8), (20, 25), (28, 30), (40, 45)]              # 0.5-0.8, 2.0-2.5, 2.8-3.0, 4.0-4.5
        found = at.movement(t, runs, 1.0, 9.0, 0.5)
        self.assertEqual((found["status"], found["first"], found["last"]), ("ok", 20, 30))   # 2.8 follows 2.5 within 0.5 s; 4.0 does not follow 3.0
        self.assertAlmostEqual(found["onset_s"], 2.0)
        self.assertAlmostEqual(found["end_s"], 3.1)                                           # the sample after the last moving one
        self.assertEqual(at.movement(t, runs, 0.6, 9.0, 0.5)["status"], "moving_at_leader_onset")
        self.assertEqual(at.movement(t, runs, 4.6, 9.0, 0.5)["status"], "not_found")
        self.assertEqual(at.movement(t, runs, 1.0, 1.9, 0.5)["status"], "not_found")          # the first run after the origin starts after the limit
        cut = at.movement(t, runs, 1.0, 2.3, 0.5)
        self.assertEqual((cut["end_censored"], round(cut["end_s"], 6)), (1, 2.3))             # still moving when the window closes

    def test_peak_fraction_goes_back_from_the_peak(self):
        t = np.arange(0, 3, 0.01)
        speed = np.clip(1 - np.abs(t - 1.5) / 0.5, 0, None)       # a triangle from 1.0 to 2.0 with its peak 1 at 1.5
        time, status = at.peak_fraction_onset(t, speed, 0.5, 3.0, 0.0, 0.10, 0.05)
        self.assertEqual(status, "ok")
        self.assertAlmostEqual(time, 1.05, places=2)               # 10 % of the peak is reached 0.05 s after the start
        self.assertEqual(at.peak_fraction_onset(t, speed, 0.5, 3.0, 1.2, 0.10, 0.05)[1], "at_bound")
        self.assertEqual(at.peak_fraction_onset(t, speed * 0.01, 0.5, 3.0, 0.0, 0.10, 0.05)[1], "not_found")

    def test_first_dwell_needs_the_whole_dwell(self):
        t = np.arange(0, 5, 0.1)
        ok = np.zeros(50, bool)
        ok[10:12] = True   # 1.0-1.1: too short
        ok[20:25] = True   # 2.0-2.4: 0.4 s
        self.assertAlmostEqual(at.first_dwell(t, ok, 0.0, 5.0, 0.3), 2.0)
        self.assertTrue(math.isnan(at.first_dwell(t, ok, 0.0, 5.0, 0.5)))
        self.assertTrue(math.isnan(at.first_dwell(t, ok, 0.0, 2.2, 0.3)))    # the stretch may not pass the end of the window
        self.assertAlmostEqual(at.first_dwell(t, ok, 2.2, 5.0, 0.2), 2.2)    # counted from the start of the window

    def test_overlap_has_two_denominators(self):
        either, shorter = at.overlap((1.0, 2.0), (1.5, 3.0))
        self.assertAlmostEqual(either, 0.5 / 2.0)
        self.assertAlmostEqual(shorter, 0.5 / 1.0)
        self.assertEqual(at.overlap((1.0, 2.0), (2.5, 3.0)), (0.0, 0.0))
        either, shorter = at.overlap((1.0, 3.0), (1.5, 2.0))                  # one inside the other
        self.assertAlmostEqual(either, 0.25)
        self.assertAlmostEqual(shorter, 1.0)

    def test_rotation_path_and_keys(self):
        quaternions = np.array([[0, math.sin(math.radians(a) / 2), 0, math.cos(math.radians(a) / 2)] for a in (0, 10, 30, 20)])
        self.assertAlmostEqual(at.rotation_path(quaternions), 40.0, places=4)
        self.assertEqual((at.tolerance_key(0.05), at.tolerance_key(0.1), at.tolerance_key(0.15)), ("e050", "e100", "e150"))
        self.assertEqual(at.single(0.05000000074505806), 0.05)


class TrialQuantities(unittest.TestCase):
    def test_latency_movement_arrival_and_completion(self):
        with tempfile.TemporaryDirectory() as root:
            scenario = two_transitions()
            _, found = write_trial(root, "T1", scenario)
            code, tables = run(root)
            self.assertEqual(code, 0)
            transitions, parts = tables["transitions"], tables["parts"]
            self.assertEqual(len(transitions), 2)
            self.assertEqual(len(parts), 10)
            for k, expected in enumerate(found):
                line = one(transitions, order=k)
                # Shown: the first rendered row at or after the session time of the recording's onset.
                formula = scenario.session(k, expected["onset"])
                self.assertAlmostEqual(number(line, "leader_onset_by_formula_s"), formula, places=6)
                self.assertTrue(-1e-6 <= number(line, "leader_onset_shown_s") - formula <= 1 / RENDER_HZ + 1e-6)
                self.assertTrue(-1e-6 <= number(line, "shown_minus_formula_s") <= 1 / RENDER_HZ + 1e-6)
                self.assertAlmostEqual(number(line, "leader_duration_s"), expected["end"] - expected["onset"], delta=0.011)
            self.assertEqual(one(transitions, order=0)["moved_parts"], "rhand")
            self.assertEqual(one(transitions, order=1)["moved_parts"], "lhand+rhand")
            # Stillness shown before each onset: from the start of the playback, then from the end of the transition before.
            self.assertAlmostEqual(number(one(transitions, order=0), "still_before_s"), scenario.session(0, found[0]["onset"]) - START, delta=0.011)
            self.assertAlmostEqual(number(one(transitions, order=1), "still_before_s"), scenario.session(1, found[1]["onset"]) - scenario.session(0, found[0]["end"]), delta=0.021)

            # The follower copies each move after its delay, so every criterion finds the delay as the latency.
            for k, part, delay in ((0, "rhand", 0.30), (1, "rhand", 0.30), (1, "lhand", 0.45)):
                p = one(parts, order=k, part=part)
                self.assertEqual((p["leader_moved"], p["onset_status"], p["end_censored"]), ("1", "ok", "0"))
                self.assertAlmostEqual(number(p, "latency_s"), delay, delta=0.03)
                self.assertAlmostEqual(number(p, "latency_peak_s"), delay, delta=0.03)
                self.assertAlmostEqual(number(p, "latency_fixed_s"), delay, delta=0.03)
                self.assertEqual((p["onset_peak_status"], p["onset_fixed_status"]), ("ok", "ok"))
                # The movement lasts as long as the leader's, by the same rule.
                distance = 0.30 if k == 0 else 0.25
                rise, fall = crossings(distance, 1.0)
                self.assertAlmostEqual(number(p, "movement_s"), fall - rise, delta=0.04)
                self.assertAlmostEqual(number(p, "leader_distance_m"), distance, places=4)
                self.assertAlmostEqual(number(p, "peak_speed_mps"), 1.875 * distance, delta=0.02)   # peak of a minimum-jerk move
                # Arrival: the remaining distance d (1 - s) falls to the tolerance at a known point of the move.
                begin = scenario.session(k, scenario.moves[k][PARTS.index(part)][0]) + delay
                onset_shown = number(one(transitions, order=k), "leader_onset_shown_s")
                for tolerance in (0.05, 0.10, 0.15):
                    grid = np.arange(0, 1, 1e-4)
                    fraction = float(grid[np.argmax(np.array([distance * (1 - minimum_jerk(s)) <= tolerance for s in grid]))])
                    key = at.tolerance_key(tolerance)
                    self.assertAlmostEqual(number(p, f"arrival_s_{key}"), begin + fraction - onset_shown, delta=0.02)
                    self.assertAlmostEqual(number(p, f"arrival_after_end_s_{key}"), begin + fraction - number(p, "leader_end_s"), delta=0.02)
                    self.assertEqual((p[f"within_limit_{key}"], p[f"within_at_onset_{key}"]), ("1", "0"))
                self.assertAlmostEqual(number(p, "error_at_limit_m"), 0.0, places=4)
                self.assertEqual(p["view_event"], "inside")
            # Parts the leader did not move carry no latency; what they did is reported separately.
            still = one(parts, order=0, part="lhand")
            self.assertEqual((still["leader_moved"], still["latency_s"], still["arrival_s_e100"], still["within_limit_e100"]), ("0", "", "", ""))
            self.assertAlmostEqual(number(still, "follower_path_m"), 0.0, places=6)
            self.assertAlmostEqual(number(one(parts, order=1, part="rhand"), "follower_path_m"), 0.25, places=3)
            self.assertEqual(one(parts, order=0, part="lfoot")["view_event"], "outside")

            # Completion: every moved part has arrived; the later of the two decides.
            second = one(transitions, order=1)
            for key in ("e050", "e100", "e150"):
                slower = max(number(one(parts, order=1, part=part), f"arrival_s_{key}") for part in ("lhand", "rhand"))
                self.assertAlmostEqual(number(second, f"completion_s_{key}"), slower, places=6)
                self.assertEqual(second[f"achieved_{key}"], "1")
            self.assertAlmostEqual(number(second, "completion_s_e100"), number(one(parts, order=1, part="lhand"), "arrival_s_e100"), places=6)

            # The two hands of the second transition: latencies 0.30 and 0.45, equal movements shifted by 0.15 s.
            pair = one(tables["pairs"], order=1)
            self.assertEqual((pair["part_a"], pair["part_b"]), ("lhand", "rhand"))
            self.assertAlmostEqual(number(pair, "latency_diff_s"), 0.15, delta=0.02)
            self.assertAlmostEqual(number(pair, "abs_latency_diff_s"), 0.15, delta=0.02)
            self.assertAlmostEqual(number(pair, "leader_onset_diff_s"), 0.0, places=6)
            length = number(one(parts, order=1, part="rhand"), "movement_s")
            shift = number(pair, "onset_diff_s")
            self.assertAlmostEqual(number(pair, "overlap_of_either"), (length - shift) / (length + shift), delta=0.02)
            self.assertAlmostEqual(number(pair, "overlap_of_shorter"), (length - shift) / length, delta=0.02)
            self.assertAlmostEqual(number(pair, "leader_overlap_of_either"), 1.0, places=6)
            self.assertEqual(len(tables["view_events"]), 0)

    def test_latency_counts_from_the_leaders_same_part(self):
        with tempfile.TemporaryDirectory() as root:
            # The leader's left hand starts 0.2 s after its right hand; the follower's hands each start 0.3 s after the leader's same hand.
            scenario = Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.6], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.3), LHAND: (1.6, 1.0, RIGHT, 0.3)}])
            write_trial(root, "T1", scenario)
            _, tables = run(root)
            right, left = one(tables["parts"], part="rhand"), one(tables["parts"], part="lhand")
            for p in (right, left):
                self.assertAlmostEqual(number(p, "latency_s"), 0.3, delta=0.03)
                self.assertAlmostEqual(number(p, "latency_peak_s"), 0.3, delta=0.03)
                self.assertAlmostEqual(number(p, "latency_fixed_s"), 0.3, delta=0.03)
            self.assertAlmostEqual(number(left, "onset_s") - number(right, "onset_s"), 0.2, delta=0.02)
            self.assertAlmostEqual(number(left, "leader_onset_s") - number(right, "leader_onset_s"), 0.2, delta=0.011)
            pair = one(tables["pairs"])
            self.assertAlmostEqual(number(pair, "leader_onset_diff_s"), 0.2, delta=0.011)
            self.assertAlmostEqual(number(pair, "onset_diff_s"), 0.2, delta=0.02)
            self.assertAlmostEqual(number(pair, "latency_diff_s"), 0.0, delta=0.02)   # the latencies agree although the onsets do not
            self.assertAlmostEqual(number(pair, "leader_overlap_of_shorter"), 1 - 0.2 / number(right, "movement_s"), delta=0.03)
            # The transition's own onset is its earliest part's; arrival is counted from there for both hands.
            line = one(tables["transitions"])
            self.assertAlmostEqual(number(line, "leader_onset_shown_s"), number(right, "leader_onset_s"), places=6)
            self.assertAlmostEqual(number(left, "arrival_s_e100") - number(right, "arrival_s_e100"), 0.2, delta=0.02)

    def test_tolerance_that_is_never_met_and_limit_that_is_missed(self):
        with tempfile.TemporaryDirectory() as root:
            # The right hand stays 0.08 m off its target; in the second transition it answers 2.6 s late, the left hand 1.6 s late.
            offset = np.zeros((5, 3))
            offset[RHAND] = [0.0, 0.0, 0.08]
            write_trial(root, "T1", two_transitions(delay_right=2.6, delay_left=1.6, offset=offset))
            _, tables = run(root)
            # The limit counts from the leader's end, not from its onset: the left hand arrives more than 2 s after the onset and is still in time.
            in_time = one(tables["parts"], order=1, part="lhand")
            self.assertGreater(number(in_time, "arrival_s_e100"), 2.05)
            self.assertLess(number(in_time, "arrival_after_end_s_e100"), 1.95)
            self.assertEqual(in_time["within_limit_e100"], "1")
            first, late = one(tables["parts"], order=0, part="rhand"), one(tables["parts"], order=1, part="rhand")
            self.assertEqual((first["arrival_s_e050"], first["within_limit_e050"]), ("", "0"))      # 0.08 m off: never within 0.05 m
            self.assertEqual(first["within_limit_e100"], "1")
            self.assertAlmostEqual(number(first, "error_min_m"), 0.08, places=4)
            self.assertAlmostEqual(number(first, "error_at_limit_m"), 0.08, places=4)
            # Seen from the eyes at (0, 1.6, 0) the offset along z is partly depth and partly sideways; the two parts make up the whole.
            self.assertAlmostEqual(number(first, "depth_at_limit_m") ** 2 + number(first, "lateral_at_limit_m") ** 2, 0.08 ** 2, places=6)
            self.assertGreater(number(first, "depth_at_limit_m"), 0.02)
            self.assertEqual(late["onset_status"], "ok")
            self.assertAlmostEqual(number(late, "latency_s"), 2.6, delta=0.03)
            self.assertEqual(late["within_limit_e100"], "0")                                          # arrives, but after the limit
            self.assertNotEqual(late["arrival_s_e100"], "")
            line = one(tables["transitions"], order=1)
            self.assertEqual((line["achieved_e100"], line["achieved_e050"]), ("0", "0"))
            self.assertNotEqual(line["completion_s_e100"], "")
            self.assertEqual(line["completion_s_e050"], "")
            self.assertEqual(one(tables["transitions"], order=0)["achieved_e100"], "1")

    def test_onset_that_cannot_be_told(self):
        with tempfile.TemporaryDirectory() as root:
            # One trial in which the right hand never moves.
            write_trial(root, "T1", Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, None)}]))
            # One in which it answers the first transition, and for the second starts 0.1 s before the leader does.
            write_trial(root, "T2", Scenario(holds=[1.5, 2.0], final_hold=3.0, hold_points=[1.0, 3.2, 5.6],
                                             moves=[{RHAND: (1.4, 1.0, RIGHT, 0.3)}, {RHAND: (3.6, 1.0, UP, -0.1)}]), row=2)
            _, tables = run(root)
            never = one(tables["parts"], trial="T1", order=0, part="rhand")
            self.assertEqual((never["onset_status"], never["latency_s"], never["movement_s"]), ("not_found", "", ""))
            self.assertEqual((never["arrival_s_e100"], never["within_limit_e100"]), ("", "0"))
            self.assertEqual(one(tables["transitions"], trial="T1", order=0)["achieved_e100"], "0")
            answered, early = one(tables["parts"], trial="T2", order=0, part="rhand"), one(tables["parts"], trial="T2", order=1, part="rhand")
            self.assertEqual(answered["onset_status"], "ok")
            self.assertEqual((early["onset_status"], early["latency_s"]), ("moving_at_leader_onset", ""))
            # Arrival does not need an onset: the hand that started early still reaches the posture.
            self.assertEqual(early["within_limit_e100"], "1")
            summary = one(tables["summary"], level="participant", part="ALL", view_event="ALL", measure="latency_s")
            self.assertEqual((summary["n"], summary["n_missing"]), ("1", "2"))

    def test_playback_rate_scales_the_shown_times(self):
        with tempfile.TemporaryDirectory() as root:
            scenario = two_transitions(rate=2.0)
            _, found = write_trial(root, "T1", scenario)
            _, tables = run(root)
            line = one(tables["transitions"], order=1)
            self.assertEqual(line["rate"], "2")
            resume = scenario.starts[1] + scenario.holds[1]
            self.assertAlmostEqual(number(line, "leader_onset_shown_s"), resume + (found[1]["onset"] - scenario.points[1]) / 2, delta=0.011)
            self.assertAlmostEqual(number(line, "leader_duration_s"), (found[1]["end"] - found[1]["onset"]) / 2, delta=0.011)
            # The fixed-threshold criterion looks at the leader as shown: twice as fast, so its onset comes earlier in the move.
            p = one(tables["parts"], order=1, part="rhand")
            self.assertLess(number(p, "leader_onset_fixed_s"), number(p, "leader_onset_s") + 0.02)

    def test_partner_point_leaving_and_coming_back_into_view(self):
        with tempfile.TemporaryDirectory() as root:
            scenario = two_transitions(delay_right=0.9)
            # The partner's right hand is out of both eyes' view from 0.2 s into the second transition's move until 0.7 s into it.
            move_start = scenario.session(1, 3.6)
            gone, back = move_start + 0.2, move_start + 0.7
            write_trial(root, "T1", scenario, outside=lambda time: {RHAND} if gone <= time < back else set(),
                        head_yaw=lambda time: 20.0 * min(max((time - back) / 0.5, 0.0), 1.0))
            _, tables = run(root)
            event = one(tables["view_events"], part="rhand")
            self.assertAlmostEqual(number(event, "exit_s"), gone, delta=0.011)
            self.assertAlmostEqual(number(event, "entry_s"), back, delta=0.011)
            self.assertAlmostEqual(number(event, "outside_s"), 0.5, delta=0.011)
            self.assertEqual((event["exit_transition_index"], event["entry_transition_index"], event["entry_phase"], event["leader_moved_at_entry"], event["eyes_valid_throughout"]), ("2", "2", "1", "1", "1"))
            # At re-entry the leader's hand is 0.7 s into its 1 s move and the follower has not started (delay 0.9 s).
            self.assertAlmostEqual(number(event, "error_at_entry_m"), 0.25 * minimum_jerk(0.7), delta=0.01)
            # The follower then closes in: the gap between the two identical moves 0.9 s apart falls to 0.10 m at a known time.
            grid = np.arange(back, back + 3, 1e-3)
            gap = np.array([0.25 * (minimum_jerk(time - move_start) - minimum_jerk(time - move_start - 0.9)) for time in grid])
            self.assertAlmostEqual(number(event, "reentry_to_tolerance_s_e100"), float(grid[np.argmax(gap <= 0.10)]) - back, delta=0.025)
            # The head turns 20 degrees in the half second after the re-entry and not before it.
            self.assertAlmostEqual(number(event, "head_turn_after_deg"), 20.0, delta=0.5)
            self.assertAlmostEqual(number(event, "head_turn_before_deg"), 0.0, delta=0.01)
            p = one(tables["parts"], order=1, part="rhand")
            self.assertEqual((p["view_event"], p["exits"], p["entries"], p["outside_at_onset"]), ("reentry", "1", "1", "0"))
            self.assertEqual(one(tables["parts"], order=1, part="lhand")["view_event"], "inside")
            self.assertEqual(one(tables["parts"], order=0, part="rhand")["view_event"], "inside")
            row = one(tables["summary"], level="participant", part="ALL", view_event="reentry", measure="arrival_s", tolerance_m="0.1")
            self.assertEqual(row["n"], "1")
            self.assertEqual(one(tables["summary"], level="participant", part="ALL", view_event="inside", measure="arrival_s", tolerance_m="0.1")["n"], "2")
            # The time from re-entry to within tolerance is summarised per part and over the parts.
            for part in ("rhand", "ALL"):
                row = one(tables["summary"], level="participant", part=part, view_event="reentry", measure="reentry_to_tolerance_s", tolerance_m="0.1")
                self.assertAlmostEqual(number(row, "mean"), number(event, "reentry_to_tolerance_s_e100"), places=6)
            # With "out when either eye loses it" the same flags give the same event (both eyes agree here).
            _, other_rule = run(root, "--view-rule", "any-out")
            self.assertEqual(len(other_rule["view_events"]), 1)

    def test_point_lost_by_one_eye_only_counts_by_the_rule(self):
        with tempfile.TemporaryDirectory() as root:
            scenario = two_transitions()
            move_start = scenario.session(1, 3.6)
            write_trial(root, "T1", scenario, outside_left=lambda time: {RHAND} if move_start + 0.2 <= time < move_start + 0.7 else set())
            _, both_out = run(root)
            self.assertEqual(len(both_out["view_events"]), 0)                       # the right eye still has it: not outside
            self.assertEqual(one(both_out["parts"], order=1, part="rhand")["view_event"], "inside")
            _, any_out = run(root, "--view-rule", "any-out")
            self.assertAlmostEqual(number(one(any_out["view_events"], part="rhand"), "outside_s"), 0.5, delta=0.011)
            self.assertEqual(one(any_out["parts"], order=1, part="rhand")["view_event"], "reentry")

    def test_rows_without_eye_record_leave_the_view_unknown(self):
        with tempfile.TemporaryDirectory() as root:
            write_trial(root, "T1", two_transitions(), eyes_from=START + 2.0)
            _, tables = run(root)
            self.assertEqual(one(tables["parts"], order=0, part="rhand")["view_event"], "unknown")
            self.assertEqual(one(tables["parts"], order=1, part="rhand")["view_event"], "inside")


class Aggregation(unittest.TestCase):
    def build(self, root):
        single_right = Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.30)}])
        single_left = Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{LHAND: (1.4, 1.0, RIGHT, 0.40)}])
        both = Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.36), LHAND: (1.4, 1.0, RIGHT, 0.50)}])
        slow = Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.60), LHAND: (1.4, 1.0, RIGHT, 0.60)}])
        write_trial(root, "P01_right", single_right, condition="right_alone", display="single_rhand_self1", other=[RHAND], row=1)
        write_trial(root, "P01_left", single_left, condition="left_alone", display="single_lhand_self1", other=[LHAND], row=2)
        write_trial(root, "P01_both_first", slow, condition="both", row=3, attempt=1)          # run again later: not counted
        write_trial(root, "P01_both", both, condition="both", row=3, attempt=2)
        write_trial(root, "P01_practice", slow, condition="both", row=4, kind="practice")     # practice: not counted
        write_trial(root, "P01_mock", slow, condition="both", row=5, source="Synthetic")      # mock input: not read
        write_trial(root, "P01_invalid", both, condition="both", row=6, valid=False)          # invalid: counted unless --only-valid
        # A second participant with other delays.
        write_trial(root, "P02_right", Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.20)}]),
                    participant="P02", session="P02_S1", condition="right_alone", display="single_rhand_self1", other=[RHAND], row=1)
        write_trial(root, "P02_both", Scenario(holds=[1.5], final_hold=3.0, hold_points=[1.0, 3.2], moves=[{RHAND: (1.4, 1.0, RIGHT, 0.30), LHAND: (1.4, 1.0, RIGHT, 0.30)}]),
                    participant="P02", session="P02_S1", condition="both", row=2)

    def test_which_trials_count_and_how_participants_are_averaged(self):
        with tempfile.TemporaryDirectory() as root:
            self.build(root)
            code, tables = run(root)
            self.assertEqual(code, 0)
            trials = {r["trial"]: r for r in tables["trials"]}
            self.assertNotIn("P01_mock", trials)
            self.assertEqual((trials["P01_both_first"]["superseded"], trials["P01_both_first"]["used"]), ("1", "0"))
            self.assertEqual((trials["P01_both"]["superseded"], trials["P01_both"]["used"]), ("0", "1"))
            self.assertEqual((trials["P01_practice"]["kind"], trials["P01_practice"]["used"]), ("practice", "0"))
            self.assertEqual((trials["P01_invalid"]["valid"], trials["P01_invalid"]["used"]), ("0", "1"))
            self.assertEqual(trials["P01_right"]["single_part"], "rhand")
            self.assertEqual(trials["P01_both"]["single_part"], "")
            # Unused trials stay in the per-part table with their flag.
            self.assertEqual(one(tables["parts"], trial="P01_practice", part="rhand")["used"], "0")
            # P01 "both", right hand: the two counted trials (0.36 s twice); the superseded 0.60 s is left out.
            row = one(tables["summary"], level="participant", participant="P01", condition="both", part="rhand", view_event="ALL", measure="latency_s")
            self.assertEqual(row["n"], "2")
            self.assertAlmostEqual(number(row, "mean"), 0.36, delta=0.03)
            both_parts = one(tables["summary"], level="participant", participant="P01", condition="both", part="ALL", view_event="ALL", measure="latency_s")
            self.assertEqual(both_parts["n"], "4")
            self.assertAlmostEqual(number(both_parts, "mean"), 0.43, delta=0.03)
            # Over participants: the mean of the participants' means, not of all samples.
            p02 = one(tables["summary"], level="participant", participant="P02", condition="both", part="ALL", view_event="ALL", measure="latency_s")
            overall = one(tables["summary"], level="overall", condition="both", part="ALL", view_event="ALL", measure="latency_s")
            self.assertEqual((overall["n_participants"], overall["n"]), ("2", "6"))
            self.assertAlmostEqual(number(overall, "mean"), (number(both_parts, "mean") + number(p02, "mean")) / 2, places=6)
            achieved = one(tables["summary"], level="participant", participant="P01", condition="both", part="ALL", view_event="ALL", measure="achieved", tolerance_m="0.1")
            self.assertEqual((achieved["n"], achieved["mean"]), ("2", "1"))
            # --only-valid drops the invalid trial.
            _, strict = run(root, "--only-valid")
            self.assertNotIn("P01_invalid", {r["trial"] for r in strict["trials"]})
            self.assertEqual(one(strict["summary"], level="participant", participant="P01", condition="both", part="rhand", view_event="ALL", measure="latency_s")["n"], "1")
            # --participant keeps one participant.
            _, only = run(root, "--participant", "P02")
            self.assertEqual({r["participant"] for r in only["trials"]}, {"P02"})

    def test_increase_over_the_trials_that_show_one_point(self):
        with tempfile.TemporaryDirectory() as root:
            self.build(root)
            _, tables = run(root, "--only-valid")
            rows = [r for r in tables["single_part_increase"] if r["participant"] == "P01" and r["measure"] == "latency_s"]
            right, left, mean = one(rows, part="rhand"), one(rows, part="lhand"), one(rows, part="ALL")
            # Right hand: 0.36 s against 0.30 s alone = +20 %. Left hand: 0.50 s against 0.40 s alone = +25 %.
            self.assertAlmostEqual(number(right, "increase"), 0.20, delta=0.06)
            self.assertAlmostEqual(number(left, "increase"), 0.25, delta=0.06)
            self.assertAlmostEqual(number(mean, "increase"), (number(right, "increase") + number(left, "increase")) / 2, places=6)
            self.assertAlmostEqual(number(right, "increase"), (number(right, "value") - number(right, "reference_value")) / number(right, "reference_value"), places=6)
            self.assertEqual((right["reference_own_points"], right["reference_rate_matched"], right["condition"], right["display"]), ("5", "1", "both", "points"))
            # The reference of each hand is its own single-part trial.
            self.assertAlmostEqual(number(right, "reference_value"), 0.30, delta=0.03)
            self.assertAlmostEqual(number(left, "reference_value"), 0.40, delta=0.03)
            # P02 has no single-part trial of the left hand: only the right hand gets a value, and the mean over parts is that value.
            other = [r for r in tables["single_part_increase"] if r["participant"] == "P02" and r["measure"] == "latency_s"]
            self.assertEqual(sorted(r["part"] for r in other), ["ALL", "rhand"])
            self.assertAlmostEqual(number(one(other, part="rhand"), "increase"), 0.5, delta=0.12)
            # The arrival time has its increase too, per tolerance.
            arrival = one([r for r in tables["single_part_increase"] if r["participant"] == "P01" and r["measure"] == "arrival_s" and r["tolerance_m"] == "0.1"], part="rhand")
            reference, value = number(arrival, "reference_value"), number(arrival, "value")
            self.assertAlmostEqual(value - reference, 0.06, delta=0.03)   # the same move, started 0.06 s later
            # The single-part trials themselves are not compared with anything.
            self.assertFalse([r for r in tables["single_part_increase"] if r["condition"] == "right_alone"])

    def test_difference_between_two_named_conditions(self):
        with tempfile.TemporaryDirectory() as root:
            self.build(root)
            _, tables = run(root, "--only-valid", "--pair", "both:right_alone")
            row = one(tables["contrasts"], participant="P01", measure="latency_s")
            self.assertEqual((row["condition_a"], row["condition_b"], row["n_a"], row["n_b"]), ("both", "right_alone", "2", "1"))
            self.assertAlmostEqual(number(row, "difference"), 0.43 - 0.30, delta=0.04)
            self.assertAlmostEqual(number(row, "difference"), number(row, "mean_a") - number(row, "mean_b"), places=6)

    def test_figures_are_written_from_the_tables(self):
        with tempfile.TemporaryDirectory() as root:
            self.build(root)
            out = Path(root) / "figures"
            self.assertEqual(at.main(["--logs", str(root), "--out", str(out)]), 0)
            for name in ("fig1_onset_latency.png", "fig2_single_part_increase.png", "fig3_completion.png", "fig4_view_events.png", "fig5_part_pairs.png"):
                self.assertTrue((out / name).is_file() and (out / name).stat().st_size > 2000, name)
            parameters = json.loads((out / "parameters.json").read_text(encoding="utf-8"))
            self.assertEqual((parameters["tolerances"], parameters["dwell"], parameters["time_limit"], parameters["view_rule"]), ([0.05, 0.1, 0.15], 0.3, 2.0, "both-out"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
