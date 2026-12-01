"""移行の再生で行った試行のログを、アプリのコードを使わずに計算し直して照合する。

仕様は docs/posture_transition_spec.md。確かめること：
  1. 種から静止の長さを作り直し、事象 transition_schedule と一致するか（§6.3）
  2. 時刻の対応（§6.2）から transitions.csv と、静止の開始・再開の事象を作り直し、一致するか
  3. render_frames.csv の 3 列が、時刻の対応と矛盾しないか。静止の行で、表示した相手の 5 点が動いていないか
  4. 表示した相手の 5 点が、録画の同じ時刻の 5 頂点（順運動学で計算し直す）に配置の変換を掛けたものと一致するか
  5. 録画から移行の検出（§4）と確認の項目（§5.2）を計算し直し、試行が使った leader_transitions.json と一致するか

  python Tools/audit_transition_logs.py                              エディタの 1 分の確認が保存した試行を照合する
  python Tools/audit_transition_logs.py <試行のフォルダ>             録画は、同じ出力フォルダの recordings/<録画の ID> を使う
  python Tools/audit_transition_logs.py <試行のフォルダ> --recording <録画のフォルダ>
"""
import argparse
import bisect
import csv
import json
import math
import sys
from pathlib import Path

PARTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
PARENTS = [-1, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 9, 9, 12, 13, 14, 16, 17, 18, 19, 20, 21]
MASK = (1 << 64) - 1
# フレームの時刻はミリ秒の整数なので、限界ちょうどのフレームが多い。丸めで外れないよう、時間の比較にこの余裕を置く（§4.1）。
TIME_TOLERANCE = 1e-6


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def read_rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def exact(settings, names):
    """設定の秒数と倍率を、アプリと同じ読み方にする（§0.2 の t）。

    アプリの設定は単精度で、JSON には 0.30000001192092896 のように書かれる。アプリは、これを 10 進の有効 7 桁（0.3）に直して使う。
    """
    return {name: (float(f"{value:.7g}") if name in names else value) for name, value in settings.items()}


def close(a, b, tolerance, what):
    assert abs(a - b) <= tolerance, f"{what}: 計算し直した値 {a!r} と、記録の値 {b!r} が合わない"


# ---- 乱数と時刻の対応（§6.2、§6.3） ----

def splitmix64(seed, count):
    state, values = seed, []
    for _ in range(count):
        state = (state + 0x9E3779B97F4A7C15) & MASK
        z = state
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK
        z ^= z >> 31
        values.append((z >> 11) / 2 ** 53)
    return values


def build_plan(saved, settings, first, last, seed):
    transitions = saved["transitions"]
    n = last - first + 1
    points = [transitions[first - 1 + i]["start_s"] for i in range(n)]
    points.append(transitions[last]["start_s"] if last < len(transitions) else saved["final_hold_s"])
    x = splitmix64(seed, n)
    holds = [settings["holdMinSeconds"] + (settings["holdMaxSeconds"] - settings["holdMinSeconds"]) * x[i] for i in range(n)]
    holds[0] += settings["firstHoldExtraSeconds"]
    holds.append(settings["finalHoldSeconds"])
    starts = [0.0]
    for i in range(n):
        starts.append(starts[i] + holds[i] + (points[i + 1] - points[i]) / settings["rate"])
    return {"n": n, "points": points, "holds": holds, "starts": starts, "rate": settings["rate"], "total": starts[n] + holds[n], "first": first, "last": last}


def shown(plan, u):
    """経過時間 u で表示する録画の時刻と、移行の番号、状態（0 静止、1 再生、2 最後の静止）。"""
    n, u = plan["n"], max(0.0, u)
    if u >= plan["starts"][n]:
        return plan["points"][n], plan["last"], 2
    i = 0
    while i + 1 < n and u >= plan["starts"][i + 1]:
        i += 1
    resume = plan["starts"][i] + plan["holds"][i]
    if u < resume:
        return plan["points"][i], plan["first"] + i, 0
    return min(plan["points"][i] + (u - resume) * plan["rate"], plan["points"][i + 1]), plan["first"] + i, 1


def trial_time(plan, i, recording_time):
    return plan["starts"][i] + plan["holds"][i] + (recording_time - plan["points"][i]) / plan["rate"]


# ---- 順運動学と 5 頂点（録画の生データから） ----

def multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx, aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def rotate(q, v):
    x, y, z, _ = multiply(multiply(q, (v[0], v[1], v[2], 0.0)), (-q[0], -q[1], -q[2], q[3]))
    return (x, y, z)


def add(a, b):
    return tuple(p + q for p, q in zip(a, b))


def subtract(a, b):
    return tuple(p - q for p, q in zip(a, b))


def norm(v):
    return math.sqrt(sum(x * x for x in v))


def yaw_rotation(degrees):
    half = math.radians(degrees) / 2
    return (0.0, math.sin(half), 0.0, math.cos(half))


def room_apply(room, p):
    return add(rotate(yaw_rotation(room["yawDegrees"]), p), (room["translation"]["x"], room["translation"]["y"], room["translation"]["z"]))


def forward(row, offsets, convention):
    positions, rotations = [None] * 24, [None] * 24
    for j in range(24):
        raw = [float(row[f"q{j}_{c}"]) for c in "abcd"]
        q = tuple(raw) if convention["order"] == 0 else (raw[1], raw[2], raw[3], raw[0])
        size = norm(q)
        if size < 1e-6:
            assert j in (10, 11, 22, 23), f"関節 {j} の四元数が 0"
            q = (0.0, 0.0, 0.0, 1.0)
        else:
            q = tuple(c / size for c in q)
        parent = PARENTS[j]
        rotations[j] = q if parent < 0 or convention["rotationSpace"] == 1 else multiply(rotations[parent], q)
        positions[j] = (float(row["trans_x"]), float(row["trans_y"]), float(row["trans_z"])) if parent < 0 else add(positions[parent], rotate(rotations[parent], offsets[j]))
    return positions, rotations


def load_track(recording, definition):
    """録画の時刻が 0 以上のフレームの、時刻・5 頂点・頭の回転・骨盤の回転（部屋の座標）。全フレームの時刻と 5 頂点も返す（再生の補間用）。"""
    meta = read_json(recording / "meta.json")
    rows = read_rows(recording / "rebocap_frames.csv")
    settings = meta["settings"]
    offsets = [(o["x"], o["y"], o["z"]) for o in settings["skeleton"]["offsets"]]
    origin = meta["recording_motion_start_tp_ms"] or int(rows[0]["tp_ms"])
    room, room_q = meta["room_transform"], yaw_rotation(meta["room_transform"]["yawDegrees"])
    head_offset = (definition["headOffset"]["x"], definition["headOffset"]["y"], definition["headOffset"]["z"])
    every_time, every_vertices, track = [], [], {"t": [], "v": [], "head": [], "pelvis": []}
    for row in rows:
        positions, rotations = forward(row, offsets, settings["convention"])
        offset = rotate(rotations[15], head_offset) if definition["headOffsetSpace"] == 1 else head_offset
        joints = [20 if definition["useWrists"] else 22, 21 if definition["useWrists"] else 23, 10 if definition["useFootJoints"] else 7, 11 if definition["useFootJoints"] else 8]
        vertices = [room_apply(room, add(positions[15], offset))] + [room_apply(room, positions[j]) for j in joints]
        time = (int(row["tp_ms"]) - origin) / 1000.0
        every_time.append(time)
        every_vertices.append(vertices)
        if time >= 0:
            track["t"].append(time)
            track["v"].append(vertices)
            track["head"].append(multiply(room_q, rotations[15]))
            track["pelvis"].append(multiply(room_q, rotations[0]))
    return meta, rows, every_time, every_vertices, track


def lerp(a, b, s):
    return tuple(p + (q - p) * s for p, q in zip(a, b))


def sample(times, vertices, time):
    """再生と同じ補間：前後のフレームの線形補間。範囲の外は端の値。"""
    time = max(0.0, min(times[-1], time))
    hi = min(bisect.bisect_left(times, time), len(times) - 1)
    lo = max(0, hi - 1)
    s = 0.0 if hi == lo else (time - times[lo]) / (times[hi] - times[lo])
    return [lerp(vertices[lo][j], vertices[hi][j], s) for j in range(5)]


# ---- 移行の検出と確認の項目（§4、§5.2） ----

def slerp(a, b, s):
    dot = sum(p * q for p, q in zip(a, b))
    if dot < 0:
        b, dot = tuple(-c for c in b), -dot
    if dot > 0.9995:
        q = lerp(a, b, s)
    else:
        angle = math.acos(dot)
        q = tuple((math.sin((1 - s) * angle) * p + math.sin(s * angle) * r) / math.sin(angle) for p, r in zip(a, b))
    size = norm(q)
    return tuple(c / size for c in q)


def angle_between(a, b):
    size = norm(a) * norm(b)
    return 0.0 if size < 1e-15 else math.degrees(math.acos(max(-1.0, min(1.0, sum(p * q for p, q in zip(a, b)) / size))))


def outside(head_position, head_rotation, point, view):
    d = rotate((-head_rotation[0], -head_rotation[1], -head_rotation[2], head_rotation[3]), subtract(point, head_position))
    if d[2] <= 0:
        return True
    return abs(d[0]) > d[2] * math.tan(math.radians(view["viewHalfHorizontalDeg"])) or abs(d[1]) > d[2] * math.tan(math.radians(view["viewHalfVerticalDeg"]))


def detect(track, detection, view):
    t, v, n = track["t"], track["v"], len(track["t"])
    window = detection["speedWindowSeconds"]
    speed, moving = [], []
    for j in range(5):
        row, a, b = [], 0, 0
        for i in range(n):
            while t[a] < t[i] - window / 2 - TIME_TOLERANCE:
                a += 1
            b = max(b, i)
            while b + 1 < n and t[b + 1] <= t[i] + window / 2 + TIME_TOLERANCE:
                b += 1
            row.append(norm(subtract(v[b][j], v[a][j])) / (t[b] - t[a]) if b > a else 0.0)
        flags, i = [False] * n, 0
        while i < n:
            if row[i] < detection["speedThreshold"]:
                i += 1
                continue
            last = i
            while last + 1 < n and row[last + 1] >= detection["speedThreshold"]:
                last += 1
            if t[last] - t[i] >= detection["minMoveSeconds"] - TIME_TOLERANCE:
                flags[i:last + 1] = [True] * (last + 1 - i)
            i = last + 1
        speed.append(row)
        moving.append(flags)
    active = [any(moving[j][i] for j in range(5)) for i in range(n)]
    runs, i = [], 0
    while i < n:
        if not active[i]:
            i += 1
            continue
        last = i
        while last + 1 < n and active[last + 1]:
            last += 1
        if runs and t[i] - t[runs[-1][1]] < detection["minHoldSeconds"] - TIME_TOLERANCE:
            runs[-1][1] = last
        else:
            runs.append([i, last])
        i = last + 1
    found, ignored = [], 0
    for first, last in runs:
        end = min(last + 1, n - 1)
        parts = []
        for j in range(5):
            delta = subtract(v[end][j], v[first][j])
            indices = [i for i in range(first, last + 1) if moving[j][i]]
            moved = norm(delta) >= detection["minDisplacement"] and bool(indices)
            pelvis_forward = rotate(track["pelvis"][first], (0, 0, 1))
            heading = math.degrees(math.atan2(pelvis_forward[0], pelvis_forward[2]))
            parts.append({"name": PARTS[j], "moved": moved, "delta": delta, "distance_m": norm(delta), "displacement": rotate(yaw_rotation(-heading), delta),
                          "onset_s": t[indices[0]] if moved else -1, "end_s": t[min(indices[-1] + 1, n - 1)] if moved else -1,
                          "bursts": sum(1 for i in indices if i == first or not moving[j][i - 1]),
                          "path_m": sum(norm(subtract(v[i + 1][j], v[i][j])) for i in range(first, end)), "peak_speed_mps": max(speed[j][first:end + 1])})
        if not any(p["moved"] for p in parts):
            ignored += 1
            continue
        onsets = [p["onset_s"] for p in parts if p["moved"]]
        previous_end = found[-1]["active_end_s"] if found else 0.0
        static_before = t[first] - previous_end
        found.append({"index": len(found) + 1, "active_start_s": t[first], "active_end_s": t[end], "onset_s": min(onsets), "end_s": max(p["end_s"] for p in parts if p["moved"]),
                      "onset_spread_s": max(onsets) - min(onsets), "static_before_s": static_before, "start_s": t[first] - min(detection["leadSeconds"], static_before / 2),
                      "moved_count": len(onsets), "parts": parts})
        # 両手がどちらも動いた移行：二つの位置の差のなす角と、長い方 ÷ 短い方（§5.2）。
        left, right = parts[1], parts[2]
        if left["moved"] and right["moved"]:
            lengths = norm(left["delta"]), norm(right["delta"])
            found[-1]["hand_direction_angle_deg"], found[-1]["hand_distance_ratio"] = angle_between(left["delta"], right["delta"]), max(lengths) / min(lengths)
        else:
            found[-1]["hand_direction_angle_deg"], found[-1]["hand_distance_ratio"] = -1, -1
    final_hold = min(found[-1]["active_end_s"] + detection["tailSeconds"], t[-1]) if found else t[-1]

    def at(time):
        lo = max(0, min(bisect.bisect_right(t, time) - 1, n - 1))
        hi = min(lo + 1, n - 1)
        if hi == lo or time <= t[lo]:
            return v[lo], track["head"][lo]
        s = (time - t[lo]) / (t[hi] - t[lo])
        return [lerp(v[lo][j], v[hi][j], s) for j in range(5)], slerp(track["head"][lo], track["head"][hi], s)

    def direction(rotation):
        f = rotate(rotation, (0, 0, 1))
        return math.degrees(math.atan2(f[0], f[2])), math.degrees(math.asin(max(-1.0, min(1.0, f[1]))))

    for k, record in enumerate(found):
        start, to = record["start_s"], found[k + 1]["start_s"] if k + 1 < len(found) else final_hold
        (p0, r0), (p1, r1) = at(start), at(to)
        record["hand_separation_start_deg"] = angle_between(subtract(p0[1], p0[0]), subtract(p0[2], p0[0]))
        record["hand_separation_end_deg"] = angle_between(subtract(p1[1], p1[0]), subtract(p1[2], p1[0]))
        (yaw0, pitch0), (yaw1, pitch1) = direction(r0), direction(r1)
        record["head_yaw_change_deg"] = (yaw1 - yaw0 + 180) % 360 - 180
        record["head_pitch_change_deg"] = pitch1 - pitch0
        for j in range(1, 5):
            part = record["parts"][j]
            part["eccentricity_end_deg"] = angle_between(rotate(r1, (0, 0, 1)), subtract(p1[j], p1[0]))
            part["outside_at_start"], part["outside_at_end"] = outside(p0[0], r0, p0[j], view), outside(p1[0], r1, p1[j], view)
            spans, is_open, opened = [], part["outside_at_start"], start
            for i in range(n):
                if t[i] <= start or t[i] >= to:
                    continue
                out = outside(v[i][0], track["head"][i], v[i][j], view)
                if out and not is_open:
                    is_open, opened = True, t[i]
                elif not out and is_open:
                    is_open = False
                    spans.append((opened, t[i]))
            if is_open:
                spans.append((opened, to))
            elif part["outside_at_end"]:
                spans.append((to, to))
            part["outside"] = spans

    # 視野の見当の外にいた区間を、最初の止める点から最後の止める点まで、あいだの止める点で切らずにたどる（§5.2）。
    excursions = []
    if found:
        begin = found[0]["start_s"]

        def transition_at(time):
            k = 0
            while k + 1 < len(found) and time >= found[k + 1]["start_s"]:
                k += 1
            return found[k]["index"]

        p_begin, r_begin = at(begin)
        for j in range(1, 5):
            is_out = outside(p_begin[0], r_begin, p_begin[j], view)
            current = {"part": PARTS[j], "exit_s": -1, "entry_s": -1} if is_out else None
            for i in range(n):
                if t[i] <= begin or t[i] >= final_hold:
                    continue
                out = outside(v[i][0], track["head"][i], v[i][j], view)
                if out == is_out:
                    continue
                is_out = out
                if out:
                    current = {"part": PARTS[j], "exit_s": t[i], "entry_s": -1, "exit_transition": transition_at(t[i]), "exit_position": v[i][j]}
                    continue
                current.update(entry_s=t[i], entry_transition=transition_at(t[i]), entry_position=v[i][j])
                excursions.append(current)
                current = None
            if current is not None and current["exit_s"] >= 0:
                excursions.append(current)
        excursions.sort(key=lambda x: (x["exit_s"] if x["exit_s"] >= 0 else x["entry_s"], PARTS.index(x["part"])))
    return found, final_hold, ignored, excursions


# ---- 照合 ----

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("trial", nargs="?", help="trials/ の中の試行のフォルダ。省くと、エディタの 1 分の確認が保存した試行")
parser.add_argument("--recording", help="その試行が再生した録画のフォルダ")
arguments = parser.parse_args()
if arguments.trial:
    trial = Path(arguments.trial)
    recording = Path(arguments.recording) if arguments.recording else None
else:
    result = read_json(Path(__file__).resolve().parents[1] / "Logs/quick-check-result.json")
    assert result["success"], result["message"]
    trial, recording = Path(result["transitionTrial"]), Path(arguments.recording or result["transitionRecording"])

meta = read_json(trial / "meta.json")
assert meta["playback_mode"] == "transitions", "この試行は、移行の再生で行ったものではない"
saved = read_json(trial / "leader_transitions.json")
assert saved["format"] == "fullbodyfollow-transitions" and saved["version"] == 1
if recording is None:
    recording = trial.parent.parent / "recordings" / meta["recording_id"]
events = read_rows(trial / "events.csv")
settings = exact(meta["settings"]["transition"], {"rate", "holdMinSeconds", "holdMaxSeconds", "firstHoldExtraSeconds", "finalHoldSeconds"})
plan = build_plan(saved, settings, meta["transition_first"], meta["transition_last"], meta["transition_seed"])
n = plan["n"]

# 1. 事象 transition_schedule
schedule_events = [e for e in events if e["type"] == "transition_schedule"]
assert len(schedule_events) == 1, "transition_schedule は 1 つのはず（再生が始まる前に止めた試行は照合できない）"
payload = json.loads(schedule_events[0]["data_json"])
start = payload["trial_start_s"]
close(start, meta["playback_start_session_s"], 1e-9, "試行の開始の時刻")
close(start, float(schedule_events[0]["time_s"]), 1e-9, "transition_schedule の時刻")
logged = payload["schedule"]
assert logged["seed"] == meta["transition_seed"] and logged["first"] == plan["first"] and logged["last"] == plan["last"] and logged["seed_auto"] == meta["transition_seed_auto"]
close(plan["rate"], logged["rate"], 1e-12, "倍率")
close(plan["rate"], meta["playback_rate"], 1e-12, "meta.json の倍率")
for name in ("points", "holds", "starts"):
    assert len(logged[name]) == n + 1
    for i in range(n + 1):
        close(plan[name][i], logged[name][i], 1e-9, f"{name}[{i}]")
close(plan["total"], logged["total_s"], 1e-9, "試行の長さ")
close(plan["points"][0], meta["clip_start_s"], 1e-9, "clip_start_s")
close(plan["points"][n], meta["clip_end_s"], 1e-9, "clip_end_s")
hold_min, hold_max = settings["holdMinSeconds"], settings["holdMaxSeconds"]
for i in range(n):
    extra = settings["firstHoldExtraSeconds"] if i == 0 else 0
    assert hold_min + extra - 1e-12 <= plan["holds"][i] <= hold_max + extra + 1e-12, "静止の長さが範囲の外"

# 2. 静止の開始・再開の事象と transitions.csv
hold_events = [e for e in events if e["type"] == "transition_hold_start"]
resume_events = [e for e in events if e["type"] == "transition_resume"]
for i, event in enumerate(hold_events):
    data = json.loads(event["data_json"])
    close(start + plan["starts"][i], float(event["time_s"]), 1e-9, f"静止 {i} の開始")
    close(plan["holds"][i], data["hold_s"], 1e-9, f"静止 {i} の長さ")
    close(plan["points"][i], data["rec_time_s"], 1e-9, f"静止 {i} の録画の時刻")
    assert data["final"] == (i == n) and data["order"] == min(i, n - 1) and data["transition_index"] == min(plan["first"] + i, plan["last"])
    assert float(event["time_s"]) - 1e-9 <= data["logged_at_s"], "事象を書いた時刻が、静止の開始より前"
for i, event in enumerate(resume_events):
    data = json.loads(event["data_json"])
    close(start + plan["starts"][i] + plan["holds"][i], float(event["time_s"]), 1e-9, f"再開 {i}")
    assert data["order"] == i and data["transition_index"] == plan["first"] + i
    close(plan["points"][i], data["rec_time_s"], 1e-9, f"再開 {i} の録画の時刻")
assert len(resume_events) <= n and len(hold_events) <= n + 1 and len(hold_events) - len(resume_events) in (0, 1), "静止と再開の事象の数が合わない"

table = read_rows(trial / "transitions.csv")
assert len(table) == n, "transitions.csv の行の数"
for i, row in enumerate(table):
    record = saved["transitions"][plan["first"] - 1 + i]
    assert int(row["order"]) == i and int(row["transition_index"]) == record["index"]
    resume = start + plan["starts"][i] + plan["holds"][i]
    expected = {"rate": plan["rate"], "hold_s": plan["holds"][i], "hold_start_s": start + plan["starts"][i], "resume_s": resume,
                "leader_onset_s": start + trial_time(plan, i, record["onset_s"]), "leader_end_s": start + trial_time(plan, i, record["end_s"]),
                "next_hold_start_s": start + plan["starts"][i + 1], "rec_start_s": plan["points"][i], "rec_onset_s": record["onset_s"], "rec_end_s": record["end_s"], "rec_next_hold_s": plan["points"][i + 1]}
    for name, value in expected.items():
        close(value, float(row[name]), 1e-9, f"transitions.csv の {i} 行目の {name}")
    for part in record["parts"]:
        name = part["name"]
        assert row[name + "_moved"] == ("1" if part["moved"] else "0")
        for column, value in ((name + "_rec_onset_s", part["onset_s"]), (name + "_rec_end_s", part["end_s"]),
                              (name + "_onset_s", start + trial_time(plan, i, part["onset_s"])), (name + "_end_s", start + trial_time(plan, i, part["end_s"]))):
            if part["moved"]:
                close(value, float(row[column]), 1e-9, f"transitions.csv の {i} 行目の {column}")
            else:
                assert row[column] == "NaN", f"動いていない部位の {column} は NaN のはず"
    # 次の静止の開始まで再生したかは、その静止の開始の事象があるかで分かる。
    assert row["completed"] == ("1" if len(hold_events) > i + 1 else "0"), f"transitions.csv の {i} 行目の completed"

# 3・4. render_frames.csv
render = read_rows(trial / "render_frames.csv")
following = [row for row in render if row["other_shown"] == "1"]
assert following, "相手を表示した描画フレームが無い"
leader_meta, leader_rows, every_time, every_vertices, track = load_track(recording, meta["settings"]["vertices"])
assert leader_meta["recording_id"] == meta["recording_id"] == saved["recording_id"], "録画の ID が合わない"
assert len(leader_rows) == saved["frames"] and int(leader_rows[0]["tp_ms"]) == saved["first_tp_ms"] and int(leader_rows[-1]["tp_ms"]) == saved["last_tp_ms"], "録画と leader_transitions.json が合わない"
placement = meta["placement_transform"]
latency = meta["max_frame_interval_s"] + 0.005
seen, frozen, worst = set(), {}, 0.0
for row in render:
    if row["other_shown"] != "1":
        assert row["playback_rec_time_s"] == "NaN" and row["transition_index"] == "-1" and row["transition_phase"] == "-1", "相手を表示していない行の 3 列"
for row in following:
    rec, index, phase = float(row["playback_rec_time_s"]), int(row["transition_index"]), int(row["transition_phase"])
    u = float(row["time_s"]) - start
    # 行の値は、その描画フレームの更新の時点で決めたもの。行の時刻より少し前の時点の値になる。
    assert shown(plan, u - latency)[0] - 1e-9 <= rec <= shown(plan, u)[0] + 1e-9, f"time_s={row['time_s']} の playback_rec_time_s が、時刻の対応と合わない"
    i = index - plan["first"]
    assert 0 <= i < n, "transition_index が範囲の外"
    if phase == 0:
        close(plan["points"][i], rec, 1e-9, "静止の行の録画の時刻")
    elif phase == 1:
        assert plan["points"][i] - 1e-9 <= rec <= plan["points"][i + 1] + 1e-9, "再生の行の録画の時刻が、その移行の区間の外"
    else:
        assert phase == 2 and index == plan["last"]
        close(plan["points"][n], rec, 1e-9, "最後の静止の行の録画の時刻")
    close(rec - plan["points"][0], float(row["playback_time_s"]), 1e-9, "playback_time_s")
    seen.add(phase)
    other = [tuple(float(row[f"other_{part}_{axis}"]) for axis in "xyz") for part in PARTS]
    if phase != 1:
        assert frozen.setdefault((phase, index), other) == other, f"静止のあいだに相手の 5 点が動いた（time_s={row['time_s']}）"
    expected = [room_apply(placement, p) for p in sample(every_time, every_vertices, rec)]
    worst = max(worst, max(norm(subtract(a, b)) for a, b in zip(expected, other)))
assert worst < 1e-4, f"表示した相手の 5 点が、録画の同じ時刻の 5 頂点と {worst} m ずれている"

# 5. 検出と確認の項目
detection = exact(saved["detection"], {"speedWindowSeconds", "minMoveSeconds", "minHoldSeconds", "leadSeconds", "tailSeconds", "shortStaticSeconds", "longStaticSeconds"})
found, final_hold, ignored, excursions = detect(track, detection, saved["view"])
assert len(found) == len(saved["transitions"]), f"移行の数：計算し直すと {len(found)}、記録は {len(saved['transitions'])}"
assert ignored == saved["ignored"], "移行にしなかった区間の数"
close(final_hold, saved["final_hold_s"], 1e-6, "最後の止める点")
close(track["t"][-1], saved["duration_s"], 1e-9, "録画の長さ")
for mine, theirs in zip(found, saved["transitions"]):
    label = f"移行 {theirs['index']}"
    for name in ("start_s", "active_start_s", "active_end_s", "onset_s", "end_s", "static_before_s", "onset_spread_s"):
        close(mine[name], theirs[name], 1e-6, f"{label} の {name}")
    close(mine["end_s"] - mine["onset_s"], theirs["duration_s"], 1e-6, f"{label} の duration_s")
    assert mine["moved_count"] == theirs["moved_count"]
    for name in ("hand_separation_start_deg", "hand_separation_end_deg", "head_yaw_change_deg", "head_pitch_change_deg"):
        close(mine[name], theirs[name], 1e-2, f"{label} の {name}")
    for a, b in zip(mine["parts"], theirs["parts"]):
        what = f"{label} の {b['name']}"
        assert a["moved"] == b["moved"] and a["bursts"] == b["bursts"], f"{what}：動いた部位か、区間の数"
        close(a["onset_s"], b["onset_s"], 1e-6, what + " の動き出し")
        close(a["end_s"], b["end_s"], 1e-6, what + " の動き終わり")
        close(a["onset_s"] - mine["onset_s"] if a["moved"] else -1, b["onset_delay_s"], 1e-6, what + " の動き出しの遅れ")
        close(a["distance_m"], b["distance_m"], 1e-5, what + " の距離")
        close(a["path_m"], b["path_m"], 1e-4, what + " の経路の長さ")
        close(a["peak_speed_mps"], b["peak_speed_mps"], 1e-4, what + " の速さの最大")
        for axis, value in zip("xyz", a["displacement"]):
            close(value, b["displacement"][axis], 1e-5, what + " の向きの成分 " + axis)
        if b["name"] == "head":
            continue
        close(a["eccentricity_end_deg"], b["eccentricity_end_deg"], 1e-2, what + " の、正面からの角度")
        assert a["outside_at_start"] == b["outside_at_start"] and a["outside_at_end"] == b["outside_at_end"] and len(a["outside"]) == len(b["outside"]), what + "：視野の見当の内外"
        for (begin, finish), span in zip(a["outside"], b["outside"]):
            close(begin, span["from_s"], 1e-6, what + " が視野の見当の外に出る時刻")
            close(finish, span["to_s"], 1e-6, what + " が視野の見当の内に戻る時刻")

# 版 1.4.0 で足した項目（両手の動きのなす角と距離の比、視野の見当の外にいた区間、静止の二つの注意）。それより前の区間のファイルには無い。
later = "excursions" in saved
if later:
    for mine, theirs in zip(found, saved["transitions"]):
        close(mine["hand_direction_angle_deg"], theirs["hand_direction_angle_deg"], 1e-2, f"移行 {theirs['index']} の、両手の動きのなす角")
        close(mine["hand_distance_ratio"], theirs["hand_distance_ratio"], 1e-4, f"移行 {theirs['index']} の、両手の距離の比")
    assert len(excursions) == len(saved["excursions"]), f"視野の見当の外にいた区間の数：計算し直すと {len(excursions)}、記録は {len(saved['excursions'])}"
    for mine, theirs in zip(excursions, saved["excursions"]):
        what = f"{theirs['part']} が視野の見当の外にいた区間"
        assert mine["part"] == theirs["part"], what
        for side in ("exit", "entry"):
            close(mine[side + "_s"], theirs[side + "_s"], 1e-6, f"{what} の {side}_s")
            if mine[side + "_s"] >= 0:
                assert mine[side + "_transition"] == theirs[side + "_transition"], f"{what} の {side}_transition"
                for axis, value in zip("xyz", mine[side + "_position"]):
                    close(value, theirs[side + "_position"][axis], 1e-5, f"{what} の {side}_position の {axis}")
        if mine["exit_s"] >= 0 and mine["entry_s"] >= 0:
            close(mine["entry_s"] - mine["exit_s"], theirs["outside_s"], 1e-6, what + " の長さ")
            close(norm(subtract(mine["entry_position"], mine["exit_position"])), theirs["exit_entry_distance_m"], 1e-5, what + " の、出た所と入った所の距離")
        else:
            assert theirs["outside_s"] == -1 and theirs["exit_entry_distance_m"] == -1, what + "：出入りの片方が無いのに、長さか距離がある"
    expected_notes = set()
    for record in found:
        if record["static_before_s"] < detection["shortStaticSeconds"]:
            expected_notes.add((record["index"], "short"))
        elif record["index"] > 1 and record["static_before_s"] > detection["longStaticSeconds"]:
            expected_notes.add((record["index"], "long"))
    logged_notes = set()
    for warning in saved["warnings"]:
        if "the body was still for" in warning:
            logged_notes.add((int(warning.split(":")[0].split()[1]), "short" if "still for only" in warning else "long"))
    assert expected_notes == logged_notes, f"演者の静止の注意：計算し直すと {sorted(expected_notes)}、記録は {sorted(logged_notes)}"

print(f"試行：{trial}")
print(f"録画：{recording}")
print(f"移行 {plan['first']}〜{plan['last']}（{n} 個）、倍率 {plan['rate']}、種 {meta['transition_seed']}、試行の長さ {plan['total']:.3f} s")
print("静止の長さ（s）：" + ", ".join(f"{h:.3f}" for h in plan["holds"]))
print(f"描画フレーム {len(render)} 行（相手を表示 {len(following)} 行、状態 {sorted(seen)}）、表示と録画の差の最大 {worst * 1000:.4f} mm")
print(f"静止の開始の事象 {len(hold_events)}、再開の事象 {len(resume_events)}、transitions.csv {len(table)} 行")
print(f"検出：移行 {len(found)} 個、移行にしなかった区間 {ignored}。保存された値と一致" + (f"（両手の動きの角と比、視野の見当の外にいた区間 {len(excursions)} 個、静止の注意を含む）" if later else ""))
print("照合に成功")
