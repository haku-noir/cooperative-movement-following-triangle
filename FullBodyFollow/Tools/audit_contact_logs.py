"""接触キャリブレーションの記録（contacts/<日時>/）から、すき間と推定を計算し直して、アプリが保存した値と照合する。

アプリのコードは使わない（順運動学・体表の点・最小二乗をここで書き直している）。仕様は docs/fullbody_follow_spec.md §2.4.2。

  python Tools/audit_contact_logs.py                      エディタの 1 分の確認が保存した記録を照合する
  python Tools/audit_contact_logs.py <記録のフォルダ>     その記録を照合する
  python Tools/audit_contact_logs.py <フォルダ> --min-sensitivity 0.3 --exclude lpalm_lankle,rpalm_rankle
                                                          条件を変えて推定し直す（照合はしない。結果を表示するだけ）
"""
import argparse
import csv
import json
import math
import sys
from pathlib import Path

PARENTS = [-1, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 9, 9, 12, 13, 14, 16, 17, 18, 19, 20, 21]


def offsets(m):
    o = [(0.0, 0.0, 0.0)] * 24
    o[1], o[2] = (-m["hipWidth"] / 2, -m["hipDrop"], 0), (m["hipWidth"] / 2, -m["hipDrop"], 0)
    o[3], o[6], o[9] = (0, m["pelvisToSpine1"], 0), (0, m["spine1ToSpine2"], 0), (0, m["spine2ToSpine3"], 0)
    o[12], o[15] = (0, m["spine3ToNeck"], 0), (0, m["neckToHead"], 0)
    o[4] = o[5] = (0, -m["thigh"], 0)
    o[7] = o[8] = (0, -m["shank"], 0)
    o[10] = o[11] = (0, 0, m["ankleToToe"])
    o[13], o[14] = (-m["collarWidth"] / 2, m["collarRise"], 0), (m["collarWidth"] / 2, m["collarRise"], 0)
    half = (m["shoulderWidth"] - m["collarWidth"]) / 2
    o[16], o[17] = (-half, m["shoulderRise"], 0), (half, m["shoulderRise"], 0)
    o[18], o[19] = (-m["upperArm"], 0, 0), (m["upperArm"], 0, 0)
    o[20], o[21] = (-m["forearm"], 0, 0), (m["forearm"], 0, 0)
    o[22], o[23] = (-m["hand"], 0, 0), (m["hand"], 0, 0)
    return o


def multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx, aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def rotate(q, v):
    x, y, z, w = multiply(multiply(q, (v[0], v[1], v[2], 0.0)), (-q[0], -q[1], -q[2], q[3]))
    return (x, y, z)


def add(a, b):
    return tuple(p + q for p, q in zip(a, b))


def subtract(a, b):
    return tuple(p - q for p, q in zip(a, b))


def norm(v):
    return math.sqrt(sum(x * x for x in v))


def forward(q96, trans, m, convention):
    """24 関節の位置と回転。成分の順と、ローカルかグローバルかは記録の設定に従う。"""
    o = offsets(m)
    positions, rotations = [None] * 24, [None] * 24
    for j in range(24):
        raw = q96[4 * j:4 * j + 4]
        q = tuple(raw) if convention["order"] == 0 else (raw[1], raw[2], raw[3], raw[0])
        size = norm(q)
        if size < 1e-6:
            assert j in (10, 11, 22, 23), f"関節 {j} の四元数が 0"
            q = (0.0, 0.0, 0.0, 1.0)
        else:
            q = tuple(c / size for c in q)
        parent = PARENTS[j]
        rotations[j] = q if parent < 0 or convention["rotationSpace"] == 1 else multiply(rotations[parent], q)
        positions[j] = tuple(trans) if parent < 0 else add(positions[parent], rotate(rotations[parent], o[j]))
    return positions, rotations


def head_top(m):
    identity = [0.0, 0.0, 0.0, 1.0] * 24
    positions, _ = forward(identity, (0.0, 0.0, 0.0), m, {"order": 0, "rotationSpace": 0})
    root = m["ankleHeight"] - min(positions[7][1], positions[8][1])
    return m["height"] - (root + positions[15][1])


def point(name, positions, rotations, m, top):
    t, w = m["handThickness"] / 2, m["ankleBreadth"] / 2
    joint, frame, local = {
        "LeftPalm": (22, 20, (0, -t, 0)), "RightPalm": (23, 21, (0, -t, 0)), "HeadTop": (15, 15, (0, top, 0)),
        "LeftInnerAnkle": (7, 4, (w, 0, 0)), "RightInnerAnkle": (8, 5, (-w, 0, 0)),
        "LeftOuterAnkle": (7, 4, (-w, 0, 0)), "RightOuterAnkle": (8, 5, (w, 0, 0))}[name]
    return add(positions[joint], rotate(rotations[frame], local))


def gap(step, m, convention):
    frame = step["frame"]
    positions, rotations = forward(frame["q"], (frame["trans"]["x"], frame["trans"]["y"], frame["trans"]["z"]), m, convention)
    top = head_top(m)
    return subtract(point(step["pointA"], positions, rotations, m, top), point(step["pointB"], positions, rotations, m, top))


def eigen(matrix):
    """対称行列の固有値と固有ベクトル（列）。巡回ヤコビ法。"""
    n = len(matrix)
    m = [row[:] for row in matrix]
    v = [[1.0 if i == j else 0.0 for j in range(n)] for i in range(n)]
    for _ in range(100):
        off = sum(m[p][q] ** 2 for p in range(n) for q in range(p + 1, n))
        if off <= 1e-30 * sum(m[p][p] ** 2 for p in range(n)) or off == 0:
            break
        for p in range(n - 1):
            for q in range(p + 1, n):
                if m[p][q] == 0:
                    continue
                theta = (m[q][q] - m[p][p]) / (2 * m[p][q])
                t = 1.0 if theta == 0 else math.copysign(1.0, theta) / (abs(theta) + math.sqrt(theta * theta + 1))
                c = 1 / math.sqrt(t * t + 1)
                s = t * c
                for i in range(n):
                    m[i][p], m[i][q] = c * m[i][p] - s * m[i][q], s * m[i][p] + c * m[i][q]
                for i in range(n):
                    m[p][i], m[q][i] = c * m[p][i] - s * m[q][i], s * m[p][i] + c * m[q][i]
                for i in range(n):
                    v[i][p], v[i][q] = c * v[i][p] - s * v[i][q], s * v[i][p] + c * v[i][q]
    return [m[i][i] for i in range(n)], v


def reduce(jacobian, r, rows, min_sensitivity):
    n = len(jacobian[0])
    normal = [[sum(jacobian[k][i] * jacobian[k][j] for k in rows) for j in range(n)] for i in range(n)]
    right = [-sum(jacobian[k][i] * r[k] for k in rows) for i in range(n)]
    values, vectors = eigen(normal)
    kept = [value > 0 and math.sqrt(value) >= min_sensitivity for value in values]
    delta = [0.0] * n
    for e in range(n):
        if kept[e]:
            dot = sum(vectors[i][e] * right[i] for i in range(n))
            for i in range(n):
                delta[i] += vectors[i][e] * dot / values[e]
    return delta, values, vectors, kept


def solve(measured, convention, steps, names, min_sensitivity):
    before = [gap(step, measured, convention) for step in steps]
    r = [component for vector in before for component in vector]
    jacobian = [[0.0] * len(names) for _ in r]
    for i, name in enumerate(names):
        moved = dict(measured)
        moved[name] += 0.5
        for s, step in enumerate(steps):
            changed = gap(step, moved, convention)
            for c in range(3):
                jacobian[3 * s + c][i] = (changed[c] - before[s][c]) / 0.5
    delta, values, vectors, kept = reduce(jacobian, r, range(len(r)), min_sensitivity)
    estimated = dict(measured)
    for name, change in zip(names, delta):
        estimated[name] += change
    after = [gap(step, estimated, convention) for step in steps]
    left = []
    for s in range(len(steps)):
        without, _, _, _ = reduce(jacobian, r, [k for k in range(len(r)) if k // 3 != s], min_sensitivity)
        left.append(norm([r[3 * s + c] + sum(jacobian[3 * s + c][i] * without[i] for i in range(len(names))) for c in range(3)]) if len(steps) > 1 else -1.0)
    determined = [sum(vectors[i][e] ** 2 for e in range(len(names)) if kept[e]) for i in range(len(names))]
    return {"before": before, "after": after, "leaveOneOut": left, "estimated": estimated, "determined": determined,
            "sensitivities": sorted((math.sqrt(max(0.0, value)) for value in values), reverse=True), "directions": sum(kept)}


def rms(vectors):
    return math.sqrt(sum(norm(v) ** 2 for v in vectors) / len(vectors)) if vectors else 0.0


parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("session", nargs="?", help="contacts/ の中の記録のフォルダ。省くと、エディタの 1 分の確認が保存した記録")
parser.add_argument("--min-sensitivity", type=float, help="推定する方向の感度の下限を変えて推定し直す")
parser.add_argument("--estimate", help="推定する寸法の名前をカンマ区切りで指定して推定し直す")
parser.add_argument("--exclude", help="推定から外す手順の id をカンマ区切りで指定して推定し直す")
args = parser.parse_args()
project = Path(__file__).resolve().parents[1]
if args.session:
    session = Path(args.session)
else:
    result = json.loads((project / "Logs/quick-check-result.json").read_text(encoding="utf-8-sig"))
    assert result["success"], result["message"]
    session = Path(result["contacts"])
report = json.loads((session / "contacts.json").read_text(encoding="utf-8-sig"))
meta = json.loads((session / "meta.json").read_text(encoding="utf-8-sig"))
assert report["format"] == "fullbodyfollow-contacts" and report["version"] == 1, "接触キャリブレーションの記録ではありません"
assert meta["kind"] == "contacts" and not meta["trial_valid"] and "contact_calibration_only" in meta["invalid_reason"]
measured, convention, settings = report["measured"], report["convention"], report["settings"]
captured = [step for step in report["steps"] if step["status"] == "Captured"]

# 記録に入っているフレームは、生データの同じ番号の行と一致するはず。
with (session / "rebocap_frames.csv").open(encoding="utf-8-sig", newline="") as stream:
    raw = {int(row["frame_index"]): row for row in csv.DictReader(stream)}
for step in captured:
    row = raw[step["frame_index"]]
    logged = [float(row[f"q{j}_{c}"]) for j in range(24) for c in "abcd"]
    assert max(abs(a - b) for a, b in zip(logged, step["frame"]["q"])) < 1e-6, f"{step['id']}: 生データと一致しません"
    assert all(abs(float(row[f"trans_{a}"]) - step["frame"]["trans"][a]) < 1e-6 for a in "xyz"), f"{step['id']}: 骨盤の位置が生データと一致しません"
    assert int(row["tp_ms"]) == step["tp_ms"]

rerun = args.min_sensitivity is not None or args.estimate or args.exclude
names = args.estimate.split(",") if args.estimate else settings["estimate"]
threshold = args.min_sensitivity if args.min_sensitivity is not None else settings["minSensitivity"]
excluded = set(args.exclude.split(",")) if args.exclude else set()
used = [step for step in captured if (step["used"] if not rerun else True) and step["id"] not in excluded]
if not used:
    sys.exit("推定に使う接触がありません。")
fit = solve(measured, convention, used, names, threshold)

if not rerun:
    assert report["hasFit"], "記録に推定がありません: " + report["fitError"]
    saved = report["fit"]
    assert saved["contacts"] == len(used) and saved["equations"] == 3 * len(used) and saved["directions"] == fit["directions"], (saved["contacts"], saved["directions"], fit["directions"])
    for parameter, share in zip(saved["parameters"], fit["determined"]):
        assert abs(parameter["measured"] - measured[parameter["name"]]) < 1e-7
        assert abs(parameter["estimated"] - fit["estimated"][parameter["name"]]) < 2e-5, (parameter["name"], parameter["estimated"], fit["estimated"][parameter["name"]])
        assert abs(parameter["determined"] - share) < 1e-3, (parameter["name"], parameter["determined"], share)
    for a, b in zip(saved["sensitivities"], fit["sensitivities"]):
        assert abs(a - b) < 1e-3, (saved["sensitivities"], fit["sensitivities"])
    for step, before, after, left in zip(used, fit["before"], fit["after"], fit["leaveOneOut"]):
        for axis, x, y in zip("xyz", before, after):
            assert abs(step["gapBefore"][axis] - x) < 2e-5 and abs(step["gapAfter"][axis] - y) < 2e-5, (step["id"], axis)
        assert abs(step["leaveOneOutM"] - left) < 2e-5, (step["id"], step["leaveOneOutM"], left)
    assert abs(saved["rmsBefore"] - rms(fit["before"])) < 2e-5 and abs(saved["rmsAfter"] - rms(fit["after"])) < 2e-5
    # 設定に残る骨格は、推定する前の実測の長さから作ったもののはず。
    logged = meta["settings"]["skeleton"]["offsets"]
    adjustment = meta["settings"]["skeleton"]["measurements"]["contactAdjustment"]
    if not adjustment["applied"]:
        for expected, vector in zip(offsets(measured), logged):
            assert all(abs(e - vector[a]) < 1e-6 for e, a in zip(expected, "xyz"))

print(f"対象：{session}（{'1 人で行う方式' if report['solo'] else '実験者が押す方式'}、接触 {len(used)} / 取得 {len(captured)}）")
print(f"感度（大きい順）：{', '.join(f'{v:.3f}' for v in fit['sensitivities'])}　下限 {threshold:g}　推定した方向 {fit['directions']} / {len(names)}")
print("寸法（m）：実測 → 推定（接触で決まった割合）")
for name, share in zip(names, fit["determined"]):
    print(f"  {name:14s} {measured[name]:.4f} → {fit['estimated'][name]:.4f}  差 {100 * (fit['estimated'][name] - measured[name]):+.2f} cm  （{100 * share:.0f}%）")
print("すき間（cm）：実測の長さ → 推定の長さ（その接触を除いて推定したときの予測）")
for step, before, after, left in zip(used, fit["before"], fit["after"], fit["leaveOneOut"]):
    print(f"  {step['id']:14s} {100 * norm(before):6.2f} → {100 * norm(after):6.2f}  （{100 * left:6.2f}）  取得の窓の中の動き {100 * step['moved_m']:.2f} cm")
print(f"すき間の RMS（cm）：{100 * rms(fit['before']):.2f} → {100 * rms(fit['after']):.2f}")
print("推定し直した結果です（保存された値との照合はしていません）。" if rerun else "照合：フレーム・すき間・推定した長さ・感度が、保存された値と一致しました。")
