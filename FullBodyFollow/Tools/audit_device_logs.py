"""Check the per-eye record of a session logged on real hardware (HMD + REBOCAP). Reads only; no participant analysis.

    python Tools/audit_device_logs.py <session folder> [--baseline <older session folder>]

<session folder> is one folder under diagnostics/, trials/ or recordings/ (meta.json + render_frames.csv).
Items follow docs/stereo_robustness_pilot_spec.md section 9:
  P1  eye matrices are present            P2  eye matrices belong to the same frame as hmd_* (not one frame off)
  P3  projection is asymmetric and fixed  P6  render frame intervals (numbers only; --baseline prints an older log beside it)
plus a recomputation of every in-frustum flag from the logged matrices and positions.
P4 (what is visible through the lenses) and P5 (appearance) need a person in the headset and are not judged here.
--expect-source mock_offset_from_camera exists only to try this tool on a mock log.
"""
import argparse
import csv
import json
import math
import statistics
import sys
from pathlib import Path

POINTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
EDGES = [(a, b) for a in range(5) for b in range(a + 1, 5)]
POINT_NAMES = POINTS + [f"mid_{POINTS[a]}_{POINTS[b]}" for a, b in EDGES]
EYES = ("left", "right")
PASS, FAIL, CHECK, UNDECIDED, INFO = "合格", "不合格", "要確認", "判定できない", "参考"


def read_rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def matrix(row, prefix):
    return [[float(row[f"{prefix}_m{r}{c}"]) for c in range(4)] for r in range(4)]


def apply(m, p):
    return [m[r][0]*p[0] + m[r][1]*p[1] + m[r][2]*p[2] + m[r][3] for r in range(4)]


def inside(view, proj, p, near, far):
    """Same definition as EyeMath.Inside. Returns (flag, margin); a tiny margin is a float-rounding tie."""
    eye = apply(view, p)
    depth = -eye[2]
    clip = [sum(proj[r][c] * eye[c] for c in range(4)) for r in range(4)]
    w = clip[3]
    flag = near <= depth <= far and w > 0 and abs(clip[0]) <= w and abs(clip[1]) <= w
    scale = max(abs(w), 1e-9)
    return flag, min(abs(depth - near), abs(depth - far), abs(abs(clip[0]) - w) / scale, abs(abs(clip[1]) - w) / scale)


def eye_position(view):
    # view = [A | b] with orthonormal A, so the eye sits at -A^T b.
    return [-sum(view[r][c] * view[r][3] for r in range(3)) for c in range(3)]


def eye_rotation(view):
    """Eye-to-world rotation as a quaternion (x, y, z, w). view = Scale(1,1,-1) * TRS^-1, so the eye's
    right/up/forward axes are row 0, row 1 and minus row 2 of the view matrix."""
    m = [[view[0][i], view[1][i], -view[2][i]] for i in range(3)]
    trace = m[0][0] + m[1][1] + m[2][2]
    if trace > 0:
        s = math.sqrt(trace + 1) * 2
        q = [(m[2][1] - m[1][2]) / s, (m[0][2] - m[2][0]) / s, (m[1][0] - m[0][1]) / s, s / 4]
    elif m[0][0] > m[1][1] and m[0][0] > m[2][2]:
        s = math.sqrt(1 + m[0][0] - m[1][1] - m[2][2]) * 2
        q = [s / 4, (m[0][1] + m[1][0]) / s, (m[0][2] + m[2][0]) / s, (m[2][1] - m[1][2]) / s]
    elif m[1][1] > m[2][2]:
        s = math.sqrt(1 + m[1][1] - m[0][0] - m[2][2]) * 2
        q = [(m[0][1] + m[1][0]) / s, s / 4, (m[1][2] + m[2][1]) / s, (m[0][2] - m[2][0]) / s]
    else:
        s = math.sqrt(1 + m[2][2] - m[0][0] - m[1][1]) * 2
        q = [(m[0][2] + m[2][0]) / s, (m[1][2] + m[2][1]) / s, s / 4, (m[1][0] - m[0][1]) / s]
    return unit(q)


def unit(q):
    n = math.sqrt(sum(v * v for v in q))
    return [v / n for v in q]


def multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [aw*bx + ax*bw + ay*bz - az*by, aw*by - ax*bz + ay*bw + az*bx, aw*bz + ax*by - ay*bx + az*bw, aw*bw - ax*bx - ay*by - az*bz]


def conjugate(q):
    return [-q[0], -q[1], -q[2], q[3]]


def rotate(q, v):
    return multiply(multiply(q, [v[0], v[1], v[2], 0]), conjugate(q))[:3]


def angle_deg(q):
    return math.degrees(2 * math.atan2(math.sqrt(q[0]**2 + q[1]**2 + q[2]**2), abs(q[3])))


def rms(values):
    return math.sqrt(sum(v * v for v in values) / len(values)) if values else float("nan")


def position_spread(vectors):
    mean = [sum(v[i] for v in vectors) / len(vectors) for i in range(3)]
    return mean, rms([math.dist(v, mean) for v in vectors])


def rotation_spread(quaternions):
    aligned = [q if sum(a * b for a, b in zip(q, quaternions[0])) >= 0 else [-v for v in q] for q in quaternions]
    mean = unit([sum(q[i] for q in aligned) / len(aligned) for i in range(4)])
    return mean, rms([angle_deg(multiply(conjugate(mean), q)) for q in aligned])


def percentile(ordered, fraction):
    return ordered[min(len(ordered) - 1, int(math.ceil(fraction * len(ordered))) - 1)]


def intervals(rows, meta):
    times = [float(r["time_s"]) for r in rows]
    steps = sorted(b - a for a, b in zip(times, times[1:]))
    if not steps:
        return None
    median = statistics.median(steps)
    return {"render_frames": len(rows), "duration_s": times[-1] - times[0], "median_ms": median * 1000, "mean_ms": sum(steps) / len(steps) * 1000,
            "p95_ms": percentile(steps, .95) * 1000, "p99_ms": percentile(steps, .99) * 1000, "max_ms": steps[-1] * 1000,
            "median_rate_hz": 1 / median if median > 0 else float("nan"),
            "intervals_over_1_5x_median": sum(s > 1.5 * median for s in steps), "intervals_over_2_5x_median": sum(s > 2.5 * median for s in steps),
            "meta_mean_ms": meta.get("mean_frame_interval_s", 0) * 1000, "meta_max_ms": meta.get("max_frame_interval_s", 0) * 1000,
            "app_version": meta.get("app_version", "")}


def load(folder):
    folder = Path(folder)
    for name in ("meta.json", "render_frames.csv"):
        if not (folder / name).is_file():
            sys.exit(f"{name} が見つかりません: {folder}")
    return json.loads((folder / "meta.json").read_text(encoding="utf-8-sig")), read_rows(folder / "render_frames.csv")


parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("session", help="folder holding meta.json and render_frames.csv")
parser.add_argument("--baseline", help="an older session folder whose frame intervals are printed beside this one (P6)")
parser.add_argument("--expect-source", default="xr_stereo_camera", help="expected meta.json eye_source (default: the device source)")
parser.add_argument("--min-step-deg", type=float, default=.3, help="P2 uses rows where the HMD turned at least this much since the previous row")
parser.add_argument("--min-step-m", type=float, default=.001, help="... or moved at least this far")
parser.add_argument("--min-rows", type=int, default=30, help="P2 needs at least this many such rows")
parser.add_argument("--json", help="where to write the summary (default: Logs/device-log-audit.json in the project)")
args = parser.parse_args()
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(errors="replace")

meta, render = load(args.session)
report, lines = {"session": str(Path(args.session).resolve()), "kind": meta.get("kind"), "app_version": meta.get("app_version")}, []


def judge(item, verdict, text, **values):
    report[item] = {"verdict": verdict, **values}
    lines.append(f"[{verdict}] {item}  {text}")


def note(text):
    lines.append("        " + text)


if not render:
    sys.exit("render_frames.csv に行がありません。")
if "eyes_valid" not in render[0]:
    sys.exit("このログには片目ごとの列がありません（app_version 1.1.0 より前）。--baseline にだけ指定できます。")

# ---- P1: eye matrices are present ----
valid = [r["eyes_valid"] == "1" for r in render]
runs, start = [], None
for index, ok in enumerate(valid + [True]):
    if not ok and start is None:
        start = index
    if ok and start is not None:
        runs.append({"from_s": float(render[start]["time_s"]), "to_s": float(render[index - 1]["time_s"]), "rows": index - start})
        start = None
source, share = meta.get("eye_source", ""), sum(valid) / len(valid)
p1 = FAIL if source != args.expect_source or share < .99 else (PASS if all(valid) else CHECK)
judge("P1", p1, f"eye_source={source}（期待 {args.expect_source}）、eyes_valid=1 の行 {sum(valid)}/{len(valid)}（{share:.2%}）",
      eye_source=source, valid_rows=sum(valid), rows=len(valid), invalid_runs=runs[:20])
for run in runs[:10]:
    note(f"eyes_valid=0：{run['from_s']:.3f}〜{run['to_s']:.3f} s（{run['rows']} 行）")
hmd_valid = [r["hmd_valid"] == "1" for r in render]
note(f"hmd_valid=1 の行 {sum(hmd_valid)}/{len(render)}")

# ---- Per-row quantities shared by the checks below ----
eyes = [None] * len(render)
for index, row in enumerate(render):
    if valid[index]:
        views = {eye: matrix(row, f"{eye}_view") for eye in EYES}
        positions = {eye: eye_position(views[eye]) for eye in EYES}
        eyes[index] = {"view": views, "proj": {eye: matrix(row, f"{eye}_proj") for eye in EYES}, "position": positions,
                       "centre": [(a + b) / 2 for a, b in zip(positions["left"], positions["right"])],
                       "rotation": {eye: eye_rotation(views[eye]) for eye in EYES}}
hmd = [([float(r[f"hmd_{a}"]) for a in "xyz"], [float(r[f"hmd_q{a}"]) for a in "xyzw"]) if ok else None for r, ok in zip(render, hmd_valid)]
valid_indices = [i for i, e in enumerate(eyes) if e]

# ---- P2: the eye matrices belong to the same frame as hmd_* ----
# Under the right pairing, the eye pose expressed in the HMD's own frame is constant while the head moves.
# Compare that constancy for the HMD pose of the same row, the previous row and the next row.
selected = []
for i in range(1, len(render) - 1):
    if not (eyes[i] and hmd[i - 1] and hmd[i] and hmd[i + 1]) or min(math.hypot(*h[1]) for h in (hmd[i - 1], hmd[i], hmd[i + 1])) < .5:
        continue
    turned = angle_deg(multiply(conjugate(unit(hmd[i - 1][1])), unit(hmd[i][1])))
    if turned >= args.min_step_deg or math.dist(hmd[i - 1][0], hmd[i][0]) >= args.min_step_m:
        selected.append(i)
names = {-1: "1つ前の行", 0: "同じ行", 1: "1つ後の行"}
if len(selected) < args.min_rows:
    judge("P2", UNDECIDED, f"頭が動いている行が {len(selected)} 行しかありません（{args.min_rows} 行以上が必要）。頭を速く回した区間のあるログで判定してください。", rows_used=len(selected))
else:
    spreads = {}
    for shift in names:
        local_positions, local_rotations = [], {eye: [] for eye in EYES}
        for i in selected:
            position, rotation = hmd[i + shift][0], unit(hmd[i + shift][1])
            local_positions.append(rotate(conjugate(rotation), [a - b for a, b in zip(eyes[i]["centre"], position)]))
            for eye in EYES:
                local_rotations[eye].append(multiply(conjugate(rotation), eyes[i]["rotation"][eye]))
        mean_position, spread_m = position_spread(local_positions)
        rotations = {eye: rotation_spread(local_rotations[eye]) for eye in EYES}
        spreads[shift] = {"position_rms_m": spread_m, "rotation_rms_deg": max(r[1] for r in rotations.values()), "mean_centre_offset_m": mean_position,
                          "mean_rotation_offset_deg": {eye: angle_deg(rotations[eye][0]) for eye in EYES}}
    winners = {}
    for channel, floor in (("rotation_rms_deg", .02), ("position_rms_m", .0002)):
        ordered = sorted(names, key=lambda s: spreads[s][channel])
        best, second = spreads[ordered[0]][channel], spreads[ordered[1]][channel]
        # Decisive only if the runner-up is clearly above rounding noise and at least twice as scattered as the best.
        if second >= floor and best <= .5 * second:
            winners[channel] = ordered[0]
    chosen = set(winners.values())
    if not chosen:
        verdict, text = UNDECIDED, "同じ行・前の行・後の行のどれでも、ばらつきに差が出ませんでした。頭をもっと速く回したログで判定してください。"
    elif len(chosen) > 1:
        verdict, text = CHECK, "向きと位置で結論が食い違いました：" + "、".join(f"{c}→{names[s]}" for c, s in winners.items())
    else:
        shift = chosen.pop()
        verdict = PASS if shift == 0 else FAIL
        text = "目の行列は同じ行の hmd_* と同じ時点のものです。" if shift == 0 else f"目の行列は{names[shift]}の hmd_* に一致します（1 フレームずれています）。"
    judge("P2", verdict, text + f"（頭が動いている {len(selected)} 行で判定）", rows_used=len(selected), decided_by=winners,
          spreads={names[s]: spreads[s] for s in names})
    for shift in names:
        s = spreads[shift]
        note(f"{names[shift]}の HMD から見た目の姿勢のばらつき：向き {s['rotation_rms_deg']:.4f}°、位置 {s['position_rms_m']*1000:.3f} mm")
    same = spreads[0]
    note("同じ行での一定のずれ：左右の目の中点 − HMD の位置 = (" + ", ".join(f"{v*1000:.2f}" for v in same["mean_centre_offset_m"]) + ") mm（HMD の座標）、"
         f"目の向き − HMD の向き = 左 {same['mean_rotation_offset_deg']['left']:.3f}°／右 {same['mean_rotation_offset_deg']['right']:.3f}°")

# ---- P3: projection is asymmetric, mirrored between the eyes, and constant ----
if not valid_indices:
    judge("P3", UNDECIDED, "目の行列がある行がありません。")
else:
    first = eyes[valid_indices[0]]["proj"]
    drift, changes, previous = 0.0, [], first
    for i in valid_indices:
        current = eyes[i]["proj"]
        drift = max(drift, max(abs(current[eye][r][c] - first[eye][r][c]) for eye in EYES for r in range(4) for c in range(4)))
        if any(abs(current[eye][r][c] - previous[eye][r][c]) > 1e-7 for eye in EYES for r in range(4) for c in range(4)):
            changes.append(float(render[i]["time_s"]))
        previous = current

    def half_angles(p):
        return {"left": math.degrees(math.atan((p[0][2] - 1) / p[0][0])), "right": math.degrees(math.atan((p[0][2] + 1) / p[0][0])),
                "down": math.degrees(math.atan((p[1][2] - 1) / p[1][1])), "up": math.degrees(math.atan((p[1][2] + 1) / p[1][1]))}

    def clip_planes(p):
        # OpenGL-style perspective (m32 = -1): near = m23/(m22-1), far = m23/(m22+1).
        if abs(p[3][2] + 1) > 1e-6 or abs(p[2][2] - 1) < 1e-12:
            return None, None
        return p[2][3] / (p[2][2] - 1), (p[2][3] / (p[2][2] + 1) if abs(p[2][2] + 1) > 1e-12 else None)  # None: far plane at infinity

    shift_left, shift_right = first["left"][0][2], first["right"][0][2]
    asymmetric = abs(shift_left) > 1e-4 and abs(shift_right) > 1e-4 and shift_left * shift_right < 0
    constant = drift <= 1e-6
    fov = {eye: half_angles(first[eye]) for eye in EYES}
    planes = {eye: clip_planes(first[eye]) for eye in EYES}
    separations = [math.dist(eyes[i]["position"]["left"], eyes[i]["position"]["right"]) for i in valid_indices]
    near_meta = meta.get("camera_near_clip", 0)
    near_differs = any(n is not None and near_meta > 0 and abs(n - near_meta) > .01 * near_meta for n, _ in planes.values())
    verdict = FAIL if not constant else (PASS if asymmetric and not near_differs else CHECK)
    text = ("左右非対称（左右の目で逆向き）" if asymmetric else "左右の目で逆向きの非対称になっていません") + "、" + \
           ("取得中は一定" if constant else f"取得中に変化（最大差 {drift:.3g}、変化 {len(changes)} 回）")
    judge("P3", verdict, text, left_m02=shift_left, right_m02=shift_right, max_change=drift, change_times_s=changes[:20], half_angles_deg=fov,
          near_far_from_projection={eye: planes[eye] for eye in EYES}, meta_near=near_meta, meta_far=meta.get("camera_far_clip", 0),
          eye_separation_m={"mean": sum(separations) / len(separations), "min": min(separations), "max": max(separations)})
    note(f"left_proj_m02 = {shift_left:.5f}、right_proj_m02 = {shift_right:.5f}")
    for eye in EYES:
        f = fov[eye]
        note(f"{'左' if eye == 'left' else '右'}目の視錐台：左 {f['left']:.2f}°、右 {f['right']:.2f}°、下 {f['down']:.2f}°、上 {f['up']:.2f}°"
             f"（水平 {f['right'] - f['left']:.2f}°、垂直 {f['up'] - f['down']:.2f}°）")
    for t in changes[:5]:
        note(f"射影行列が変わった時刻：{t:.3f} s")
    if near_differs:
        note(f"射影行列の近接面 {planes['left'][0]:.4f}／{planes['right'][0]:.4f} m が meta.json の camera_near_clip {near_meta:.4f} m と違います。"
             "内外フラグは meta.json の値で判定しています。")
    note(f"左右の目の間隔：平均 {report['P3']['eye_separation_m']['mean']*1000:.2f} mm"
         f"（{min(separations)*1000:.2f}〜{max(separations)*1000:.2f} mm）")

# ---- In-frustum flags: recompute from the logged matrices and positions ----
near, far = meta.get("camera_near_clip", 0), meta.get("camera_far_clip", 0)
checked = ties = 0
mismatches, set_without_matrices = [], 0
for index, row in enumerate(render):
    for side in ("other", "self"):
        vertices = [[float(row[f"{side}_{p}_{a}"]) for a in "xyz"] for p in POINTS]
        points = vertices + [[(vertices[a][i] + vertices[b][i]) / 2 for i in range(3)] for a, b in EDGES]
        for eye in EYES:
            for name, p in zip(POINT_NAMES, points):
                value = row[f"{eye}_in_{side}_{name}"]
                if not eyes[index]:
                    set_without_matrices += value != "0"
                    continue
                expected, margin = inside(eyes[index]["view"][eye], eyes[index]["proj"][eye], p, near, far)
                if margin < 1e-5:
                    ties += 1
                    continue
                checked += 1
                if value != ("1" if expected else "0") and len(mismatches) < 20:
                    mismatches.append({"time_s": float(row["time_s"]), "column": f"{eye}_in_{side}_{name}", "logged": value, "recomputed": int(expected)})
flags_ok = not mismatches and not set_without_matrices and checked > 0
judge("フラグ", PASS if flags_ok else FAIL, f"内外フラグ {checked} 件を行列と位置から計算し直して" + ("一致" if flags_ok else "不一致あり") +
      f"（境界上の {ties} 件は除外）", recomputed=checked, boundary_ties_skipped=ties, mismatches=mismatches, flags_set_without_matrices=set_without_matrices)
for m in mismatches[:5]:
    note(f"不一致：t={m['time_s']:.3f} s {m['column']} 記録 {m['logged']}／再計算 {m['recomputed']}")
if set_without_matrices:
    note(f"行列が無い行でフラグが 1 になっている箇所：{set_without_matrices} 件")

# ---- P6: render frame intervals (numbers, not a verdict) ----
timing = intervals(render, meta)
judge("P6", INFO, "描画フレームの間隔（合否は付けません）", this=timing)


def timing_line(label, t):
    note(f"{label}：中央値 {t['median_ms']:.2f} ms（{t['median_rate_hz']:.1f} Hz）、平均 {t['mean_ms']:.2f}、95% {t['p95_ms']:.2f}、99% {t['p99_ms']:.2f}、最大 {t['max_ms']:.2f} ms、"
         f"中央値の 1.5 倍超 {t['intervals_over_1_5x_median']} 回、2.5 倍超 {t['intervals_over_2_5x_median']} 回／{t['render_frames']} 行"
         f"（meta.json：平均 {t['meta_mean_ms']:.2f}、最大 {t['meta_max_ms']:.2f} ms）")


if timing:
    timing_line("このログ", timing)
if args.baseline:
    baseline_meta, baseline_rows = load(args.baseline)
    baseline = intervals(baseline_rows, baseline_meta)
    report["P6"]["baseline"] = baseline
    if baseline:
        timing_line(f"比較のログ（app_version {baseline['app_version'] or '不明'}）", baseline)

print(f"対象：{report['session']}（kind={report['kind']}、app_version={report['app_version']}）")
print("\n".join(lines))
print("P4（レンズ越しに見える範囲との差）と P5（見え方）は、このスクリプトでは判定しません。")
output = Path(args.json) if args.json else Path(__file__).resolve().parents[1] / "Logs/device-log-audit.json"
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
print(f"詳細：{output}")
sys.exit(1 if any(isinstance(v, dict) and v.get("verdict") == FAIL for v in report.values()) else 0)
