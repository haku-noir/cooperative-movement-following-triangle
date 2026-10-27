"""Verify the default synthetic smoke run's raw/render/event correspondence; no participant analysis."""
import bisect
import csv
import json
import math
from pathlib import Path

project = Path(__file__).resolve().parents[1]
result = json.loads((project / "Logs/quick-check-result.json").read_text(encoding="utf-8-sig"))
assert result["success"], result["message"]


def read_rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


trial = Path(result["trial"])
recording = Path(result["recording"])
meta = json.loads((trial / "meta.json").read_text(encoding="utf-8-sig"))
leader_meta = json.loads((recording / "meta.json").read_text(encoding="utf-8-sig"))
raw = read_rows(trial / "rebocap_frames.csv")
render = read_rows(trial / "render_frames.csv")
events = read_rows(trial / "events.csv")
leader = read_rows(recording / "rebocap_frames.csv")
by_id = {row["frame_index"]: row for row in raw}
assert len(by_id) == len(raw), "Duplicate source frame indices"
assert len(raw) == meta["received_frames"]
assert len(render) == meta["render_frames"]
assert meta["completed"] and meta["trial_valid"]
start = float(next(e["time_s"] for e in events if e["type"] == "trial_start"))
times = [(int(row["tp_ms"]) - leader_meta["recording_motion_start_tp_ms"]) / 1000 for row in leader]
placement = meta["placement_transform"]
yaw = math.radians(placement["yawDegrees"])
translation = placement["translation"]
state_ids = {meta["settings"]["display"]["revision"]}
for event in events:
    payload = json.loads(event["data_json"])
    if "state" in payload:
        state_ids.add(payload["state"]["revision"])

for row in render:
    source = by_id[row["source_frame_index"]]
    assert int(row["display_state_id"]) in state_ids
    for point in ["head", "lhand", "rhand", "lfoot", "rfoot"]:
        for axis in "xyz":
            assert math.isclose(float(row[f"self_{point}_{axis}"]), float(source[f"{point}_{axis}"]), abs_tol=1e-6)
    if row["hmd_valid"] == "1":
        delta = [float(row[f"hmd_{a}"]) - float(row[f"self_head_{a}"]) for a in "xyz"]
        assert math.isclose(math.sqrt(sum(v*v for v in delta)), float(row["head_delta_m"]), abs_tol=1e-6)
    if float(row["time_s"]) < start:
        assert row["other_shown"] == "0", "Partner shown before playback"
    if row["other_shown"] == "1":
        t = meta["clip_start_s"] + float(row["playback_time_s"])
        hi = min(len(times)-1, bisect.bisect_left(times, t))
        lo = max(0, hi-1)
        alpha = 0 if lo == hi else (t-times[lo])/(times[hi]-times[lo])
        for point in ["head", "lhand", "rhand", "lfoot", "rfoot"]:
            xyz = [float(leader[lo][f"{point}_{a}"]) * (1-alpha) + float(leader[hi][f"{point}_{a}"]) * alpha for a in "xyz"]
            expected = [math.cos(yaw)*xyz[0] + math.sin(yaw)*xyz[2] + translation["x"], xyz[1] + translation["y"], -math.sin(yaw)*xyz[0] + math.cos(yaw)*xyz[2] + translation["z"]]
            for axis, value in zip("xyz", expected):
                assert math.isclose(float(row[f"other_{point}_{axis}"]), value, abs_tol=2e-6)

summary = {"raw_frames": len(raw), "render_frames": len(render), "events": len(events), "all_source_indices_resolve": True, "self_positions_match_raw": True, "leader_interpolation_matches": True, "head_delta_matches": True, "baseline_partner_hidden": True}
(project / "Logs/log-audit.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
print(json.dumps(summary, indent=2))
