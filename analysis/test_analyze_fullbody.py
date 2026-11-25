#!/usr/bin/env python3
"""analyze_fullbody.py の計算を、答えが分かっている合成ログで確かめる。

    python analysis/test_analyze_fullbody.py

アプリと同じ形式のログ（meta.json・render_frames.csv・events.csv）を一時フォルダに作り、解析の出力を期待値と比べる。
人の測定データは使わない。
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
import analyze_fullbody as af  # noqa: E402

PARTS, EDGE_NAMES = af.PARTS, af.EDGE_NAMES
POINTS = PARTS + ["mid_" + n for n in EDGE_NAMES]
RATE, EYE = 100.0, np.array([0.0, 1.6, 0.0])
TARGET = {"head": [0.0, 1.6, 0.02], "lhand": [-0.3, 1.2, 0.5], "rhand": [0.3, 1.2, 0.5], "lfoot": [-0.2, 0.1, 0.4], "rfoot": [0.2, 0.1, 0.4]}


def header():
    """Same column order as RenderCsv.Header() in the app."""
    h = ["time_s", "hmd_valid", "hmd_x", "hmd_y", "hmd_z", "hmd_qx", "hmd_qy", "hmd_qz", "hmd_qw", "playback_time_s"]
    h += [f"{side}_{part}_{axis}" for side in ("other", "self") for part in PARTS for axis in "xyz"]
    h += ["source_frame_index", "head_delta_x", "head_delta_y", "head_delta_z", "head_delta_m", "display_state_id", "self_shown", "other_shown", "eyes_valid"]
    h += [f"{eye}_{kind}_m{r}{c}" for eye in ("left", "right") for kind in ("view", "proj") for r in range(4) for c in range(4)]
    h += [f"{eye}_in_{side}_{point}" for eye in ("left", "right") for side in ("other", "self") for point in POINTS]
    return h + ["rebocap_head_qx", "rebocap_head_qy", "rebocap_head_qz", "rebocap_head_qw", "head_yaw_delta_deg", "head_angle_delta_deg"]


def side(vertices, perimeter, midpoints, enabled=True):
    on = [i in af.PERIMETER for i in range(10)]
    return {"enabled": enabled, "vertices": [vertices] * 5, "edges": [perimeter and x for x in on], "midpoints": [midpoints and x for x in on], "midlines": [midpoints] * 5}


def display(other, self_=(True, False, False), revision=0):
    return {"self": side(*self_), "other": side(*other), "linked": False, "revision": revision}


def view(eye):
    # Identity rotation: view = Scale(1,1,-1) * Translate(-eye).
    return [1, 0, 0, -eye[0], 0, 1, 0, -eye[1], 0, 0, -1, eye[2], 0, 0, 0, 1]


def write_trial(root, name, participant, states, frames, kind="trial", source="Rebocap", valid=True):
    """frames: list of dicts with t, p, shown, state (revision), self [5,3], other [5,3], flags {eye: {point: bool}} (other side)."""
    folder = Path(root) / name
    folder.mkdir(parents=True)
    meta = {"kind": kind, "participant_id": participant, "trial_index": 1, "input_source": source, "eye_source": "xr_stereo_camera", "trial_valid": valid, "completed": True,
            "invalid_reason": [], "recording_id": "REC", "clip_start_s": 0.0, "clip_end_s": 10.0, "app_version": "1.1.0", "settings": {"display": states[0]}}
    (folder / "meta.json").write_text(json.dumps(meta), encoding="utf-8")
    with (folder / "events.csv").open("w", encoding="utf-8", newline="") as stream:
        stream.write("time_s,type,data_json\n")
        for time, state in states[1:]:  # quoted the way the app's Csv.Quote does
            stream.write(f'{time!r},"display_changed","' + json.dumps({"state": state, "appearance": {}}).replace('"', '""') + '"\n')
    columns = header()
    with (folder / "render_frames.csv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(columns)
        for f in frames:
            row = dict.fromkeys(columns, 0)
            row.update(time_s=repr(f["t"]), hmd_valid=1, hmd_x=EYE[0], hmd_y=EYE[1], hmd_z=EYE[2], hmd_qw=1, playback_time_s=repr(f["p"]), display_state_id=f["state"],
                       self_shown=1, other_shown=int(f["shown"]), eyes_valid=int(f.get("eyes", True)), rebocap_head_qw=1)
            for label, points in (("self", f["self"]), ("other", f["other"])):
                for part, point in zip(PARTS, points):
                    for axis, value in zip("xyz", point):
                        row[f"{label}_{part}_{axis}"] = repr(float(value))
            for eye, offset in (("left", -0.03), ("right", 0.03)):
                for index, value in enumerate(view(EYE + [offset, 0, 0]) if f.get("eyes", True) else [0] * 16):
                    row[f"{eye}_view_m{index // 4}{index % 4}"] = repr(float(value))
                for point in POINTS:
                    row[f"{eye}_in_other_{point}"] = int(f["flags"][eye][point])
            writer.writerow([row[c] for c in columns])
    return folder


def unit(v):
    return np.asarray(v, float) / np.linalg.norm(v)


def step_trial(root, name, participant, depth_levels, other=(False, True, True)):
    """Static targets. Each follower point sits depth(t) behind its target along the line of sight plus 0.04 m sideways.
    Edge rhand_rfoot is 'both ends out, midpoint in' for both eyes during 4-6 s and for the left eye only during 8-8.5 s."""
    target = np.array([TARGET[p] for p in PARTS])
    sight = np.array([unit(t - EYE) for t in target])
    sideways = np.array([unit(np.cross(s, [0.3, 0.5, 0.8])) for s in sight])
    frames = []
    for i in range(-100, 1000):  # one second with the partner hidden, then ten seconds of following
        rel = i / RATE
        depth = depth_levels[0] if rel < 4 else (depth_levels[1] if rel < 6 else depth_levels[2])
        flags = {eye: {point: point != "head" and point not in ("mid_head_lhand", "mid_head_rhand") for point in POINTS} for eye in ("left", "right")}
        hidden_ends = ("left", "right") if 4 <= rel < 6 else (("left",) if 8 <= rel < 8.5 else ())
        for eye in hidden_ends:
            flags[eye]["rhand"] = flags[eye]["rfoot"] = False
        frames.append({"t": 5 + rel, "p": max(rel, 0), "shown": rel >= 0, "state": 0, "other": target, "self": target + depth * sight + 0.04 * sideways, "flags": flags})
    return write_trial(root, name, participant, [display(other)], frames)


def moving_target(p):
    base = np.array([TARGET[part] for part in PARTS])
    phase = np.arange(5)[:, None]
    return base + np.concatenate([0.2 * np.sin(2 * math.pi * 0.5 * p + phase), 0.1 * np.sin(2 * math.pi * 0.3 * p + 2 * phase), 0 * phase], axis=1)


def lag_trial(root, name, participant, lag, offset, other=(False, True, False)):
    frames = []
    everything_in = {eye: {point: True for point in POINTS} for eye in ("left", "right")}
    for i in range(1000):
        p = i / RATE
        frames.append({"t": 20 + p, "p": p, "shown": True, "state": 0, "other": moving_target(p), "self": moving_target(max(p - lag, 0)) + offset, "flags": everything_in})
    return write_trial(root, name, participant, [display(other)], frames)


def read(path):
    with Path(path).open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def pick(rows, **where):
    found = [r for r in rows if all(r[k] == v for k, v in where.items())]
    assert len(found) == 1, f"{len(found)} rows match {where}"
    return found[0]


class AnalysisTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.logs, cls.out = Path(cls.temp.name) / "trials", Path(cls.temp.name) / "out"
        step_trial(cls.logs, "P1_1_step", "P1", (0.02, 0.10, 0.05))
        step_trial(cls.logs, "P2_1_step", "P2", (0.04, 0.20, 0.10))
        lag_trial(cls.logs, "P1_2_lag", "P1", 0.25, np.array([0.01, 0.02, 0.02]))
        # A display change half-way: points -> points + lines + midpoints.
        everything_in = {eye: {point: True for point in POINTS} for eye in ("left", "right")}
        target = np.array([TARGET[p] for p in PARTS])
        frames = [{"t": 40 + i / RATE, "p": i / RATE, "shown": True, "state": 0 if i < 500 else 1, "other": target, "self": target + [0.03, 0, 0], "flags": everything_in} for i in range(1000)]
        write_trial(cls.logs, "P2_2_change", "P2", [display((True, False, False)), (45.0, display((True, True, True), revision=1))], frames)
        # Must be ignored: a recording, and a synthetic-input trial.
        write_trial(cls.logs, "REC_1", "P1", [display((True, False, False))], frames, kind="recording")
        write_trial(cls.logs, "MOCK_1", "MOCK", [display((True, False, False))], frames, source="Synthetic")
        code = af.main(["--logs", str(cls.logs), "--out", str(cls.out), "--no-figures"])
        assert code == 0
        cls.tables = {name: read(cls.out / f"{name}.csv") for name in ("trials", "trial_parts", "state_by_participant", "state_overall", "runs", "before_during_after", "timecourse")}

    @classmethod
    def tearDownClass(cls):
        cls.temp.cleanup()

    def test_only_real_following_trials_are_read(self):
        self.assertEqual(sorted(r["trial"] for r in self.tables["trials"]), ["P1_1_step", "P1_2_lag", "P2_1_step", "P2_2_change"])
        step = pick(self.tables["trials"], trial="P1_1_step")
        self.assertEqual(int(step["shown_rows"]), 1000)  # the hidden second is not analysed
        self.assertAlmostEqual(float(step["followed_s"]), 10.0, places=6)

    def test_display_conditions_are_named_from_the_logged_state(self):
        self.assertEqual(pick(self.tables["trials"], trial="P1_1_step")["other_conditions"], "lines_mid")
        self.assertEqual(pick(self.tables["trials"], trial="P1_2_lag")["other_conditions"], "lines")
        self.assertEqual(af.side_label(side(True, True, False)), "points_lines")
        self.assertEqual(af.side_label(side(True, True, True)), "points_lines_mid")
        self.assertEqual(af.side_label(side(False, False, False)), "none")
        self.assertEqual(af.side_label(side(True, False, False, enabled=False)), "hidden")
        self.assertEqual(af.side_label({"enabled": True, "vertices": [True] * 5, "edges": [False] * 10}), "points")  # log from before the midpoint elements
        partial = side(True, True, False)
        partial["edges"][2] = True
        self.assertTrue(af.side_label(partial).startswith("custom:"))
        marker_only = side(False, True, True)
        marker_only["midlines"] = [False] * 5
        self.assertTrue(af.side_label(marker_only).startswith("custom:"))

    def test_a_display_change_splits_the_trial_by_row(self):
        rows = [r for r in self.tables["trial_parts"] if r["trial"] == "P2_2_change" and r["part"] == "rhand"]
        self.assertEqual({r["other_condition"]: int(r["n"]) for r in rows}, {"points": 500, "points_lines_mid": 500})

    def test_error_is_split_along_and_across_the_line_of_sight(self):
        cell = pick(self.tables["state_by_participant"], participant="P1", edge="rhand_rfoot", state=af.PRIMARY, part="rhand")
        self.assertEqual(int(cell["n"]), 200)
        self.assertAlmostEqual(float(cell["duration_s"]), 2.0, places=6)
        self.assertAlmostEqual(float(cell["depth_abs_m_mean"]), 0.10, places=6)
        self.assertAlmostEqual(float(cell["depth_signed_m_mean"]), 0.10, places=6)  # behind the target as seen from the eyes: positive
        self.assertAlmostEqual(float(cell["lateral_m_mean"]), 0.04, places=6)
        self.assertAlmostEqual(float(cell["dist_m_mean"]), math.hypot(0.10, 0.04), places=6)
        self.assertAlmostEqual(float(cell["dist_m_sd"]), 0.0, places=6)
        # The head target is 2 cm from the eye midpoint: no line of sight, so no depth component, but the distance stays.
        head = pick(self.tables["trial_parts"], trial="P1_1_step", part="head")
        self.assertEqual(head["depth_abs_m_mean"], "")
        self.assertEqual(int(head["n_depth"]), 0)
        self.assertGreater(float(head["dist_m_mean"]), 0.04)

    def test_visibility_states_use_both_eyes(self):
        def seconds(state, edge="rhand_rfoot"):
            rows = [r for r in self.tables["state_by_participant"] if r["participant"] == "P1" and r["edge"] == edge and r["state"] == state and r["part"] == edge.split("_")[1] and r["other_condition"] == "lines_mid"]
            return float(rows[0]["duration_s"]) if rows else 0.0
        self.assertAlmostEqual(seconds(af.PRIMARY), 2.0, places=6)
        self.assertAlmostEqual(seconds("ends_out_mid_in_one"), 0.5, places=6)
        self.assertAlmostEqual(seconds("all_in"), 7.5, places=6)
        # lfoot_rfoot: one end (rfoot) leaves the view -> neither 'all in' nor the primary state.
        self.assertAlmostEqual(seconds("other", "lfoot_rfoot"), 2.5, places=6)
        self.assertAlmostEqual(seconds("all_in", "lfoot_rfoot"), 7.5, places=6)
        # head_rhand: the head end and the midpoint are always out; with the hand out as well for both eyes it is 'all out'.
        self.assertAlmostEqual(seconds("all_out", "head_rhand"), 2.0, places=6)
        self.assertAlmostEqual(seconds(af.PRIMARY, "head_rhand"), 0.0, places=6)

    def test_overall_is_the_mean_of_participant_means(self):
        row = pick(self.tables["state_overall"], other_condition="lines_mid", edge="rhand_rfoot", state=af.PRIMARY, part="rfoot")
        self.assertEqual(int(row["n_participants"]), 2)
        self.assertAlmostEqual(float(row["depth_abs_m_mean"]), 0.15, places=6)
        self.assertAlmostEqual(float(row["depth_abs_m_sd"]), np.std([0.10, 0.20], ddof=1), places=6)
        pooled = pick(self.tables["state_by_participant"], participant="P1", other_condition="lines_mid", edge="ALL", state=af.PRIMARY)
        self.assertEqual(int(pooled["n"]), 400)  # one edge in the state, two end parts, 200 rows
        self.assertAlmostEqual(float(pooled["duration_s"]), 2.0, places=6)

    def test_lag_is_recovered_and_removed(self):
        for part in PARTS:
            row = pick(self.tables["trial_parts"], trial="P1_2_lag", part=part)
            self.assertAlmostEqual(float(row["lag_s"]), 0.25, delta=0.0051)
            self.assertEqual(row["lag_at_bound"], "0")
            self.assertAlmostEqual(float(row["lag_dist_m_mean"]), 0.03, delta=2e-4)
            self.assertAlmostEqual(float(row["rms_best_lag_m"]), 0.03, delta=2e-4)
            self.assertGreater(float(row["dist_m_mean"]), 0.05)  # uncompensated error contains lag x speed
            self.assertEqual(int(row["n_lag"]), 900)  # the first second (the search range) has no compensated value
        # A static target has no defined lag: the estimate sits on the bound and is flagged.
        self.assertEqual(pick(self.tables["trial_parts"], trial="P1_1_step", part="rhand")["lag_at_bound"], "1")

    def test_runs_and_their_before_and_after(self):
        runs = [r for r in self.tables["runs"] if r["trial"] == "P1_1_step" and r["edge"] == "rhand_rfoot"]
        self.assertEqual(sorted(r["part"] for r in runs), ["both", "rfoot", "rhand"])
        run = pick(runs, part="both")
        self.assertAlmostEqual(float(run["t_in_s"]), 9.0, places=6)
        self.assertAlmostEqual(float(run["duration_s"]), 2.0, places=6)
        self.assertEqual((run["censored_start"], run["censored_end"]), ("0", "0"))
        self.assertEqual((int(run["before_n_rows"]), int(run["during_n_rows"]), int(run["after_n_rows"])), (100, 200, 100))
        for phase, depth in (("before", 0.02), ("during", 0.10), ("after", 0.05)):
            self.assertAlmostEqual(float(run[f"{phase}_depth_abs_m"]), depth, places=6)
        overall = {r["phase"]: r for r in self.tables["before_during_after"] if r["level"] == "overall" and r["edge"] == "ALL" and r["other_condition"] == "lines_mid"}
        self.assertEqual(int(overall["during"]["n_runs"]), 2)
        self.assertAlmostEqual(float(overall["before"]["depth_abs_m_mean"]), 0.03, places=6)
        self.assertAlmostEqual(float(overall["during"]["depth_abs_m_mean"]), 0.15, places=6)
        self.assertAlmostEqual(float(overall["after"]["depth_abs_m_mean"]), 0.075, places=6)

    def test_time_course_steps_at_entry_and_exit(self):
        def value(align, rel, column="depth_abs_m_mean", participant="P1", level="participant"):
            rows = [r for r in self.tables["timecourse"] if r["level"] == level and r["participant"] == participant and r["other_condition"] == "lines_mid"
                    and r["align"] == align and abs(float(r["rel_time_s"]) - rel) < 1e-6]
            self.assertEqual(len(rows), 1)
            return float(rows[0][column])
        self.assertAlmostEqual(value("entry", -0.05), 0.02, places=6)
        self.assertAlmostEqual(value("entry", 0.05), 0.10, places=6)
        self.assertAlmostEqual(value("entry", -0.05, "frac_in_state"), 0.0, places=6)
        self.assertAlmostEqual(value("entry", 0.05, "frac_in_state"), 1.0, places=6)
        self.assertAlmostEqual(value("exit", -0.05), 0.10, places=6)
        self.assertAlmostEqual(value("exit", 0.05), 0.05, places=6)
        self.assertAlmostEqual(value("entry", 1.95), 0.10, places=6)  # the run lasts two seconds
        self.assertAlmostEqual(value("entry", 0.05, participant="ALL", level="overall"), 0.15, places=6)

    def test_edge_selection_and_run_length_filter(self):
        out = Path(self.temp.name) / "out2"
        self.assertEqual(af.main(["--logs", str(self.logs), "--out", str(out), "--no-figures", "--edges", "lfoot_rfoot", "--min-run-s", "3"]), 0)
        self.assertEqual({r["edge"] for r in read(out / "state_by_participant.csv")}, {"lfoot_rfoot", "ALL"})
        self.assertEqual(read(out / "runs.csv"), [])
        out = Path(self.temp.name) / "out3"
        self.assertEqual(af.main(["--logs", str(self.logs), "--out", str(out), "--no-figures", "--min-run-s", "3"]), 0)
        self.assertEqual(read(out / "runs.csv"), [])  # the only runs last two seconds


if __name__ == "__main__":
    unittest.main(verbosity=2)
