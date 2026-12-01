"""系列を使った実施のログを、アプリのコードを使わずに計算し直して照合する。

仕様は docs/trial_sequence_spec.md。確かめること：
  1. sequence.json の plan_lines・参加者の番号・元の種から、設定・行・種を作り直し、一致するか（§3、§4.3）
  2. displays が、名前から決まる状態と一致するか（§4.4）。録画の区間のファイルが、系列を作ったときのものか（§4.5）
  3. session_trials.csv の各行が系列の行と一致し、回が 1 から続き、superseded が後の回の有無と合うか（§6.2）
  4. 各試行のフォルダの meta.json の項目、開始時の表示の状態、移行の再生の設定が、系列の行と一致するか（§6.3）
  5. session_events.csv の事象が、表と、進め方の決まり（§5.2、§5.3）に合うか（§6.4）

  python Tools/audit_sequence_logs.py                       エディタの 1 分の確認が保存した実施を照合する
  python Tools/audit_sequence_logs.py <実施のフォルダ>      試行と録画は、同じ出力フォルダの trials/ と recordings/ を使う
"""
import argparse
import csv
import hashlib
import json
import re
import sys
from pathlib import Path

PARTS = ["head", "lhand", "rhand", "lfoot", "rfoot"]
# 辺の番号は、頂点の組を辞書式に並べた順（0：頭–左手 … 9：左足–右足）。外周は、頭–右手、右手–右足、右足–左足、左足–左手、左手–頭。
PERIMETER = {1, 8, 9, 5, 0}
REQUIRED = ["block", "kind", "condition", "display", "recording", "first", "last", "rate", "hold_min_s", "hold_max_s"]
DEFAULTS = {"seed_mode": "item", "advance": "manual", "auto_gap_s": 5.0, "first_hold_extra_s": 2.0, "final_hold_s": 3.0}
MASK = (1 << 64) - 1


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def read_rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def close(a, b, what, tolerance=1e-12):
    assert abs(a - b) <= tolerance, f"{what}: 計算し直した値 {a!r} と、記録の値 {b!r} が合わない"


def single(value):
    """単精度で書かれた設定の値を、アプリと同じく 10 進の有効 7 桁として読む。"""
    return float(f"{value:.7g}")


# ---- 計画から行と種を作り直す（§3、§4.3） ----

def fnv1a64(text):
    h = 0xCBF29CE484222325
    for byte in text.encode("utf-8"):
        h = ((h ^ byte) * 0x100000001B3) & MASK
    return h


def seed_of(key):
    h = fnv1a64(key)
    return (h ^ (h >> 32)) & 0x7FFFFFFF


def cells_of(line):
    cells = next(csv.reader([line]), [])
    # 引用符で囲んでいないセルの前後の空白は、アプリも落とす。ここでは、囲んだセルに前後の空白が無いものとして扱う。
    return [cell.strip() for cell in cells]


def rebuild(lines, participant, base_seed):
    settings, columns, rows = dict(DEFAULTS), None, []
    for line in lines:
        cells = cells_of(line)
        if not any(cells) or cells[0].startswith("#"):
            continue
        if columns is None:
            if cells[0] == "block":
                columns = {name: i for i, name in enumerate(cells) if name}
                assert all(name in columns for name in REQUIRED), "計画の見出しに、必要な列が無い"
                continue
            key, value = cells[0].split("=", 1)
            settings[key.strip()] = value.strip() if key.strip() in ("seed_mode", "advance") else float(value)
            continue

        def cell(name):
            return cells[columns[name]] if name in columns and columns[name] < len(cells) else ""

        row = {"number": len(rows) + 1, "block": int(cell("block")), "kind": cell("kind"), "note": cell("note"), "condition": "", "display": "", "recording_id": "",
               "first": 0, "last": 0, "rate": 0.0, "hold_min_s": 0.0, "hold_max_s": 0.0, "seed": -1, "seed_source": ""}
        if row["kind"] != "rest":
            row.update(condition=cell("condition"), display=cell("display"), recording_id=cell("recording"), first=int(cell("first")), last=int(cell("last")),
                       rate=float(cell("rate")), hold_min_s=float(cell("hold_min_s")), hold_max_s=float(cell("hold_max_s")))
            if cell("seed"):
                row.update(seed=int(cell("seed")), seed_source="plan")
            elif settings["seed_mode"] == "item":
                row.update(seed=seed_of(f"{base_seed}|{participant}|{row['recording_id']}|{row['first']}|{row['last']}"), seed_source="item")
            else:
                row.update(seed=seed_of(f"{base_seed}|{participant}|row|{row['number']}"), seed_source="row")
        rows.append(row)
    return settings, rows


# ---- 表示の名前（§4.4） ----

def side(vertices, edges=()):
    return {"enabled": True, "vertices": [j in vertices for j in range(5)], "edges": [i in edges for i in range(10)], "midpoints": [False] * 10, "midlines": [False] * 5}


def display_of(name):
    everything = set(range(5))
    if name == "points":
        return side(everything), side(everything)
    if name == "outline":
        return side(everything), side(everything, PERIMETER)
    if name == "all_edges":
        return side(everything), side(everything, set(range(10)))
    match = re.fullmatch(r"single_(head|lhand|rhand|lfoot|rfoot)_self([15])", name)
    assert match, f"知らない表示の名前：{name}"
    part = {PARTS.index(match.group(1))}
    return (side(part) if match.group(2) == "1" else side(everything)), side(part)


# ---- 照合 ----

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("session", nargs="?", help="sessions/ の中の実施のフォルダ。省くと、エディタの 1 分の確認が保存した実施")
arguments = parser.parse_args()
if arguments.session:
    session = Path(arguments.session)
else:
    result = read_json(Path(__file__).resolve().parents[1] / "Logs/quick-check-result.json")
    assert result["success"], result["message"]
    session = Path(result["sequenceSession"])
root = session.parent.parent

info = read_json(session / "session.json")
sequence_bytes = (session / "sequence.json").read_bytes()
sequence = json.loads(sequence_bytes.decode("utf-8"))
assert info["format"] == "fullbodyfollow-session" and info["version"] == 1 and sequence["format"] == "fullbodyfollow-sequence" and sequence["version"] == 1
assert info["session_id"] == session.name, "session_id がフォルダの名前と違う"
assert info["sequence_sha256"] == hashlib.sha256(sequence_bytes).hexdigest(), "sequence.json が、実施を始めたときのものと違う"
assert info["participant_id"] == sequence["participant_id"] and info["advance"] == sequence["advance"] and info["rows"] == len(sequence["rows"])
assert session.name.startswith(sequence["participant_id"] + "_")

# 1. 計画から行と種を作り直す
settings, rows = rebuild(sequence["plan_lines"], sequence["participant_id"], sequence["base_seed"])
for name in ("seed_mode", "advance"):
    assert settings[name] == sequence[name], f"設定 {name}"
for name in ("auto_gap_s", "first_hold_extra_s", "final_hold_s"):
    close(settings[name], sequence[name], f"設定 {name}")
assert len(rows) == len(sequence["rows"]), f"行の数：計画から作り直すと {len(rows)}、系列は {len(sequence['rows'])}"
for mine, theirs in zip(rows, sequence["rows"]):
    for name in ("number", "block", "kind", "condition", "display", "note", "recording_id", "first", "last", "seed", "seed_source"):
        assert mine[name] == theirs[name], f"行 {mine['number']} の {name}：計算し直すと {mine[name]!r}、系列は {theirs[name]!r}"
    for name in ("rate", "hold_min_s", "hold_max_s"):
        close(mine[name], theirs[name], f"行 {mine['number']} の {name}")
blocks = [row["block"] for row in rows]
assert blocks == sorted(blocks) and blocks[0] >= 1, "ブロックが逆戻りしている"
plan_matches = any(hashlib.sha256(prefix + ending.join(sequence["plan_lines"]).encode("utf-8")).hexdigest() == sequence["plan_sha256"]
                   for ending in ("\n", "\r\n") for prefix in (b"", b"\xef\xbb\xbf"))
trials = [row for row in rows if row["kind"] != "rest"]

# 2. 表示の状態と、録画の区間のファイル
used = []
for row in trials:
    if row["display"] not in used:
        used.append(row["display"])
assert [d["name"] for d in sequence["displays"]] == used, "displays の名前と順"
for entry in sequence["displays"]:
    own, other = display_of(entry["name"])
    assert entry["self"] == own and entry["other"] == other, f"表示 {entry['name']} の状態が、名前から決まる状態と違う"
recordings_checked = 0
assert [r["recording_id"] for r in sequence["recordings"]] == list(dict.fromkeys(row["recording_id"] for row in trials)), "recordings の名前と順"
for entry in sequence["recordings"]:
    path = root / "recordings" / entry["recording_id"] / "transitions.json"
    if not path.exists():
        continue
    recordings_checked += 1
    assert hashlib.sha256(path.read_bytes()).hexdigest() == entry["transitions_sha256"], f"録画 {entry['recording_id']} の区間のファイルが、系列を作った後に変わっている"
    assert len(read_json(path)["transitions"]) == entry["transitions"]
for row in trials:
    count = next(r["transitions"] for r in sequence["recordings"] if r["recording_id"] == row["recording_id"])
    assert 1 <= row["first"] <= row["last"] <= count, f"行 {row['number']} の移行の範囲"

# 3. session_trials.csv
table = read_rows(session / "session_trials.csv")
counts, later = {}, {}
for index, line in enumerate(table):
    row = rows[int(line["row"]) - 1]
    what = f"session_trials.csv の {index + 1} 行目"
    assert row["kind"] != "rest", what + "：休憩の行が表にある"
    for name, column in (("block", "block"), ("kind", "kind"), ("condition", "condition"), ("display", "display"), ("recording_id", "recording_id"), ("first", "first"), ("last", "last"), ("seed", "seed")):
        assert str(row[name]) == line[column], f"{what} の {column}"
    for name in ("rate", "hold_min_s", "hold_max_s"):
        close(row[name], float(line[name]), f"{what} の {name}")
    attempt = int(line["attempt"])
    if line["result"] == "skipped":
        assert attempt == 0 and line["trial_folder"] == "" and line["trial_valid"] == "" and line["superseded"] == "0", what + "：飛ばした行"
        continue
    assert line["result"] in ("completed", "stopped"), what + " の result"
    counts[row["number"]] = counts.get(row["number"], 0) + 1
    assert attempt == counts[row["number"]], f"{what}：回が 1 から続いていない"
    later[row["number"]] = index
    assert float(line["opened_s"]) <= float(line["closed_s"]), what + " の時刻"
for index, line in enumerate(table):
    if line["result"] != "skipped":
        assert line["superseded"] == ("1" if later[int(line["row"])] > index else "0"), f"session_trials.csv の {index + 1} 行目の superseded"

# 4. 各試行の meta.json
for index, line in enumerate(table):
    if line["result"] == "skipped":
        continue
    row, folder = rows[int(line["row"]) - 1], root / "trials" / line["trial_folder"]
    what = f"試行 {line['trial_folder']}"
    meta = read_json(folder / "meta.json")
    assert meta["kind"] == "trial" and meta["participant_id"] == sequence["participant_id"] and meta["trial_index"] == row["number"], what + "：参加者か試行の番号"
    assert line["trial_folder"].startswith(f"{sequence['participant_id']}_{row['number']}_"), what + "：フォルダの名前"
    assert (meta["session_id"], meta["sequence_row"], meta["sequence_block"], meta["sequence_kind"], meta["condition"], meta["display_name"], meta["attempt"]) == \
        (session.name, row["number"], row["block"], row["kind"], row["condition"], row["display"], int(line["attempt"])), what + "：系列の項目"
    assert meta["recording_id"] == row["recording_id"] and meta["playback_mode"] == "transitions", what + "：録画か再生の方式"
    assert (meta["transition_first"], meta["transition_last"], meta["transition_seed"], meta["transition_seed_auto"]) == (row["first"], row["last"], row["seed"], False), what + "：移行の範囲か種"
    close(meta["playback_rate"], row["rate"], what + " の倍率")
    used_settings = meta["settings"]["transition"]
    for name, value in (("rate", row["rate"]), ("holdMinSeconds", row["hold_min_s"]), ("holdMaxSeconds", row["hold_max_s"]),
                        ("firstHoldExtraSeconds", sequence["first_hold_extra_s"]), ("finalHoldSeconds", sequence["final_hold_s"])):
        close(single(used_settings[name]), value, f"{what} の設定 {name}")
    assert used_settings["enabled"] and used_settings["first"] == row["first"] and used_settings["last"] == row["last"] and used_settings["seed"] == row["seed"]
    own, other = display_of(row["display"])
    shown = meta["settings"]["display"]
    assert shown["self"] == own and shown["other"] == other and not shown["linked"], what + "：開始時の表示の状態が、行の表示と違う"
    assert line["trial_valid"] == ("1" if meta["trial_valid"] else "0") and meta["completed"], what + "：有効か、保存が済んだか"
    reached = (folder / "transitions.csv").exists() and all(r["completed"] == "1" for r in read_rows(folder / "transitions.csv"))
    if line["result"] == "stopped":
        assert not reached, what + "：止めた試行なのに、すべての移行が終わっている"
    else:
        assert reached, what + "：終わりまで再生した試行なのに、終わっていない移行がある"
        # 最後の静止の終わりまで再生したことは、最後の描画フレームの状態で分かる。
        final = read_rows(folder / "render_frames.csv")[-1]
        assert final["transition_phase"] == "2", what + "：最後の描画フレームが、最後の静止でない"

# 5. 事象
events = read_rows(session / "session_events.csv")
times = [float(e["time_s"]) for e in events]
assert all(a <= b + 1e-9 for a, b in zip(times, times[1:])), "事象の時刻が逆戻りしている"
assert events[0]["type"] == "session_open" and json.loads(events[0]["data_json"])["sequence_sha256"] == info["sequence_sha256"]
assert not info["closed"] or events[-1]["type"] == "session_close", "閉じた実施の最後の事象"
assert info["finished"] == any(e["type"] == "sequence_finished" for e in events), "finished と、系列の終わりの事象"
run = [line for line in table if line["result"] != "skipped"]
opens = [json.loads(e["data_json"]) for e in events if e["type"] == "trial_open"]
closes = [json.loads(e["data_json"]) for e in events if e["type"] == "trial_close"]
assert len(opens) == len(closes) == len(run), "試行を始めた・閉じた事象の数が、表と合わない"
for line, opened, closed in zip(run, opens, closes):
    assert (opened["row"], opened["attempt"], opened["trial_folder"]) == (int(line["row"]), int(line["attempt"]), line["trial_folder"]), "trial_open が表と合わない"
    assert (closed["row"], closed["attempt"], closed["result"], closed["trial_valid"]) == (int(line["row"]), int(line["attempt"]), line["result"], line["trial_valid"] == "1"), "trial_close が表と合わない"
skips = [json.loads(e["data_json"])["row"] for e in events if e["type"] == "skip"]
assert skips == [int(line["row"]) for line in table if line["result"] == "skipped"], "飛ばした事象が、表と合わない"
automatic, pending, previous = 0, None, None
for event in events:
    data = json.loads(event["data_json"])
    if event["type"] == "auto_wait":
        # 自動で始めるのは、進め方が auto で、直前の試行が終わりまで再生されて有効で、次の行が同じブロックの試行のときだけ（§5.3）。
        row = rows[data["row"] - 1]
        assert sequence["advance"] == "auto" and previous and previous["result"] == "completed" and previous["trial_valid"], "auto_wait の前の試行"
        assert previous["row"] == row["number"] - 1 and rows[previous["row"] - 1]["block"] == row["block"] and row["kind"] != "rest", "auto_wait の行"
        close(data["seconds"], sequence["auto_gap_s"], "auto_wait の秒数")
        pending = (data["row"], float(event["time_s"]))
    elif event["type"] == "trial_open":
        if data["automatic"]:
            automatic += 1
            assert pending and pending[0] == data["row"], "自動で始めた試行の前に、その行の auto_wait が無い"
            assert float(event["time_s"]) >= pending[1] + sequence["auto_gap_s"] - 1e-9, "決めた秒数より早く、自動で始まっている"
        pending, previous = None, None
    elif event["type"] == "trial_close":
        previous = data
    elif event["type"] == "rest_start":
        assert rows[data["row"] - 1]["kind"] == "rest", "rest_start の行が休憩でない"
        previous = None
    elif event["type"] in ("auto_cancelled", "trial_start_failed"):
        pending = None
    elif event["type"] in ("redo", "skip", "jump"):
        pending, previous = None, None
rests = [json.loads(e["data_json"])["row"] for e in events if e["type"] == "rest_end"]
assert all(rows[number - 1]["kind"] == "rest" for number in rests), "rest_end の行が休憩でない"

print(f"実施：{session}")
print(f"系列：参加者 {sequence['participant_id']}、元の種 {sequence['base_seed']}、{len(rows)} 行（試行 {len(trials)}、休憩 {len(rows) - len(trials)}）、進め方 {sequence['advance']}、種の決め方 {sequence['seed_mode']}")
print("計画のファイルの SHA-256：" + ("plan_lines から作り直した値と一致" if plan_matches else "plan_lines からは作り直せなかった（改行が混ざっているなど。行と種の照合は済んでいる）"))
print(f"録画の区間のファイル：{recordings_checked} / {len(sequence['recordings'])} 個を照合")
print(f"表：{len(table)} 行（行った試行 {len(run)}、飛ばした行 {len(table) - len(run)}、やり直された回 {sum(1 for line in table if line['superseded'] == '1')}）、自動で始めた試行 {automatic}")
print("照合に成功")
