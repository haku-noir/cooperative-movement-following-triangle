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

# ---- Per-eye record: recompute every in-frustum flag from the logged eye matrices and the logged positions. ----
POINTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
EDGES = [(a, b) for a in range(5) for b in range(a + 1, 5)]
PERIMETER = [1, 8, 9, 5, 0]
point_names = POINTS + [f"mid_{POINTS[a]}_{POINTS[b]}" for a, b in EDGES]
near, far = meta["camera_near_clip"], meta["camera_far_clip"]
assert meta["eye_source"] == "mock_offset_from_camera", meta["eye_source"]
separation = meta["settings"]["mockEyeSeparation"]


def matrix(row, prefix):
    return [[float(row[f"{prefix}_m{r}{c}"]) for c in range(4)] for r in range(4)]


def apply(m, p):
    return [m[r][0]*p[0] + m[r][1]*p[1] + m[r][2]*p[2] + m[r][3] for r in range(4)]


def inside(view, proj, p):
    """Returns (flag, margin). margin is the smallest relative distance to a frustum plane; tiny margins are float-rounding ties."""
    eye = apply(view, p)
    depth = -eye[2]
    clip = [proj[r][0]*eye[0] + proj[r][1]*eye[1] + proj[r][2]*eye[2] + proj[r][3]*eye[3] for r in range(4)]
    w = clip[3]
    flag = near <= depth <= far and w > 0 and abs(clip[0]) <= w and abs(clip[1]) <= w
    scale = max(abs(w), 1e-9)
    margin = min(abs(depth - near), abs(depth - far), abs(abs(clip[0]) - w) / scale, abs(abs(clip[1]) - w) / scale)
    return flag, margin


def eye_position(view):
    # view = [A | b] with orthonormal A, so the eye sits at -A^T b.
    return [-sum(view[r][c] * view[r][3] for r in range(3)) for c in range(3)]


states = {meta["settings"]["display"]["revision"]: meta["settings"]["display"]}
for event in events:
    payload = json.loads(event["data_json"])
    if "state" in payload:
        states[payload["state"]["revision"]] = payload["state"]
flag_values = set()
checked = ties = eyes_differ_rows = 0
max_centre_error = max_separation_error = 0.0
ends_out_mid_in = {eye: {f"{POINTS[a]}_{POINTS[b]}": 0 for a, b in EDGES} for eye in ("left", "right")}
shown_marker_rows = shown_midline_rows = 0
for row in render:
    assert row["eyes_valid"] == "1", "Mock render row without eye matrices"
    eyes = {eye: (matrix(row, f"{eye}_view"), matrix(row, f"{eye}_proj")) for eye in ("left", "right")}
    left_position, right_position = eye_position(eyes["left"][0]), eye_position(eyes["right"][0])
    centre = [(l + r) / 2 for l, r in zip(left_position, right_position)]
    max_centre_error = max(max_centre_error, math.dist(centre, [float(row[f"hmd_{a}"]) for a in "xyz"]))
    max_separation_error = max(max_separation_error, abs(math.dist(left_position, right_position) - separation))
    state = states[int(row["display_state_id"])]
    if row["other_shown"] == "1":
        shown_marker_rows += any(state["other"]["midpoints"])
        shown_midline_rows += any(state["other"]["midlines"])
    differ = False
    for side in ("other", "self"):
        vertices = [[float(row[f"{side}_{p}_{a}"]) for a in "xyz"] for p in POINTS]
        points = vertices + [[(vertices[a][i] + vertices[b][i]) / 2 for i in range(3)] for a, b in EDGES]
        logged = {}
        for eye in ("left", "right"):
            for name, p in zip(point_names, points):
                value = row[f"{eye}_in_{side}_{name}"]
                flag_values.add(value)
                expected, margin = inside(eyes[eye][0], eyes[eye][1], p)
                if margin < 1e-5:
                    ties += 1
                else:
                    assert value == ("1" if expected else "0"), f"{eye} {side} {name} at t={row['time_s']}: logged {value}, recomputed {expected}"
                    checked += 1
                logged[(eye, name)] = value
            if side == "other" and row["other_shown"] == "1":
                for index, (a, b) in enumerate(EDGES):
                    if logged[(eye, POINTS[a])] == "0" and logged[(eye, POINTS[b])] == "0" and logged[(eye, point_names[5 + index])] == "1":
                        ends_out_mid_in[eye][f"{POINTS[a]}_{POINTS[b]}"] += 1
        differ |= any(logged[("left", name)] != logged[("right", name)] for name in point_names)
    eyes_differ_rows += differ
assert flag_values == {"0", "1"}, "The sweep must drive the flags to both values"
assert max_centre_error < 1e-4, max_centre_error
assert max_separation_error < 1e-4, max_separation_error
assert shown_marker_rows > 0 and shown_midline_rows > 0, "Midpoint markers / midpoint lines were never on while the partner was shown"
final_state = states[max(states)]
for side in ("self", "other"):
    assert [i for i, on in enumerate(final_state[side]["midpoints"]) if on] == sorted(PERIMETER)
    assert all(final_state[side]["midlines"]) and all(final_state[side]["vertices"])

# ---- Head orientation difference: recompute from the logged HMD and REBOCAP head quaternions. ----
def forward(q):
    x, y, z, w = q
    return [2 * (x*z + w*y), 2 * (y*z - w*x), 1 - 2 * (x*x + y*y)]


def wrap(degrees):
    return (degrees + 180) % 360 - 180


rotation_rows = 0
max_yaw_error = max_angle_error = max_abs_yaw_delta = 0.0
for row in render:
    head = [float(row[f"rebocap_head_q{a}"]) for a in "xyzw"]
    assert not any(math.isnan(v) for v in head), "A displayed pose must carry its head rotation"
    assert math.isclose(math.sqrt(sum(v*v for v in head)), 1, abs_tol=1e-4)
    if row["hmd_valid"] != "1":
        assert math.isnan(float(row["head_yaw_delta_deg"])) and math.isnan(float(row["head_angle_delta_deg"]))
        continue
    hmd = [float(row[f"hmd_q{a}"]) for a in "xyzw"]
    a, b = forward(head), forward(hmd)
    logged_yaw = float(row["head_yaw_delta_deg"])
    if a[0]**2 + a[2]**2 < 1e-5 or b[0]**2 + b[2]**2 < 1e-5:
        continue  # heading undefined (or a rounding tie with that rule): the app writes NaN
    expected_yaw = wrap(math.degrees(math.atan2(b[0], b[2]) - math.atan2(a[0], a[2])))
    max_yaw_error = max(max_yaw_error, abs(wrap(logged_yaw - expected_yaw)))
    max_abs_yaw_delta = max(max_abs_yaw_delta, abs(logged_yaw))
    # Relative rotation head^-1 * hmd: angle = 2 atan2(|vector part|, |w|).
    hx, hy, hz, hw = -head[0], -head[1], -head[2], head[3]
    x, y, z, w = hmd
    relative = [hw*x + hx*w + hy*z - hz*y, hw*y - hx*z + hy*w + hz*x, hw*z + hx*y - hy*x + hz*w, hw*w - hx*x - hy*y - hz*z]
    expected_angle = math.degrees(2 * math.atan2(math.sqrt(sum(v*v for v in relative[:3])), abs(relative[3])))
    max_angle_error = max(max_angle_error, abs(float(row["head_angle_delta_deg"]) - expected_angle))
    rotation_rows += 1
assert rotation_rows > 0 and max_yaw_error < 1e-2 and max_angle_error < 1e-2, (rotation_rows, max_yaw_error, max_angle_error)
# The quick check sweeps the mock HMD's yaw by ±60° while the synthetic head keeps facing forward.
assert 55 < max_abs_yaw_delta < 65, max_abs_yaw_delta

summary = {"raw_frames": len(raw), "render_frames": len(render), "events": len(events), "all_source_indices_resolve": True, "self_positions_match_raw": True, "leader_interpolation_matches": True, "head_delta_matches": True, "baseline_partner_hidden": True,
           "head_rotation_rows_recomputed": rotation_rows, "head_yaw_delta_max_error_deg": max_yaw_error, "head_angle_delta_max_error_deg": max_angle_error, "head_yaw_delta_max_abs_deg": max_abs_yaw_delta,
           "eye_flags_recomputed_from_logged_matrices": checked, "eye_flag_boundary_ties_skipped": ties,
           "eye_centre_matches_hmd_max_error_m": max_centre_error, "eye_separation_max_error_m": max_separation_error,
           "rows_where_eyes_disagree_on_some_point": eyes_differ_rows,
           "partner_rows_with_midpoint_markers_on": shown_marker_rows, "partner_rows_with_midpoint_lines_on": shown_midline_rows,
           "partner_rows_both_ends_out_midpoint_in": ends_out_mid_in}
(project / "Logs/log-audit.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
print(json.dumps(summary, indent=2))
