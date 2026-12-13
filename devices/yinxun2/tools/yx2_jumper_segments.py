# -*- coding: utf-8 -*-
"""从映讯 GM-IX（YinXun_2）稳定性采集里抽取跳线段数据集。

段定义（2026-11-18 现场确认的拓扑）：
    OFDR → S1 → 1×8 COM → CHi → [S2 2 m UPC-UPC] → 8×8 INi → OUTj → [OUT 1/2 m UPC-APC] → 末端
    8 峰（参考系）：P1 S1末端 / P2 1×8内部 / P3 1×8 CHi / P4 8×8 INi /
                    P5 8×8输入侧 / P6 8×8矩阵后 / P7 8×8 OUTj / P8 跳线远端

    S2  = P3→P4（两根 OCS 之间的 2 m 跳线）
    OUT = P7→P8（8×8 输出跳线，OUT1~4 为 1 m、OUT5~8 为 2 m）

锚点用参考系窗口取窗内最大值，不用峰序号，避免弱峰掉出阈值时错位。
向量口径与产品 JumperFingerprint 对齐：重采样 2048 点 → 4 点滑动均值去慢变 →
零均值单位方差（float32）。相似度用 ±2 点平移搜索余弦。

运行：
    python devices/yinxun2/tools/yx2_jumper_segments.py
    python devices/yinxun2/tools/yx2_jumper_segments.py --out <dir> --jobs 16
"""

import argparse
import csv
import hashlib
import json
import math
import multiprocessing as mp
import os
import re
import statistics
import struct
import sys
import time
from array import array

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
CALIBRATION = os.path.join(ROOT, "products", "detection", "config", "yinxun2_reference_calibration.json")

DEFAULT_SESSIONS = [
    ("20261118_090917", "devices/yinxun2/capture/stability_4r_20261118_090917", "1-4"),
    ("20261117_1006", "devices/yinxun2/capture/stability_15h_20261117_1006_aborted_6rounds", "1-4"),
]

NPTS = 2048
MA_WINDOW = 4          # 去慢变滑动均值点数，与 JumperFingerprint.DetrendWindow 一致
MAX_SHIFT = 2          # 平移搜索半径，与 JumperFingerprint.MaxShift 一致
SCAN_LOW_M = 1.5       # 峰扫描下限（原生米）
SCAN_HIGH_M = 14.0     # 峰扫描上限（原生米）
REFERENCE_MARGIN_DB = 22.0
MERGE_GAP_M = 0.00925

# 参考系锚点窗口（米），由 2026-11-18 实测 8 峰位置与现场规格确定
ANCHOR_WINDOWS_REF = {
    "P3": (3.30, 3.60),
    "P4": (5.40, 5.68),
    "P7": (9.75, 10.55),
    "P8": (10.80, 12.75),
}

# 段窗口（原生米）：锚点往前取 back，留 guard
SEGMENTS = {
    "S2": {"anchor": "P4", "near": "P3", "back_m": 1.90, "guard_m": 0.05, "span_ref": (1.9, 2.3)},
    "OUT": {"anchor": "P8", "near": "P7", "back_m": 0.90, "guard_m": 0.08, "span_ref": (0.9, 2.3)},
}

MIN_PROMINENCE_DB = 25.0
MIN_VALID_RATIO = 0.75
MIN_TEMPLATE_FRAMES = 6
NAN_F32 = struct.pack("<f", float("nan"))


def fail(msg):
    sys.stderr.write("ERROR: " + msg + "\n")
    raise SystemExit(2)


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def load_levels(path):
    d = array("d")
    with open(path, "rb") as f:
        d.frombytes(f.read())
    return d


def median(values):
    return statistics.median(values)


def find_peaks(levels, pitch, margin_db):
    """阈值 = 全曲线中位 + 余量；合并间距 9.25 mm；返回原生米位置列表。"""
    merge = int(round(MERGE_GAP_M / pitch))
    threshold = median(levels) + margin_db
    lo = int(SCAN_LOW_M / pitch)
    hi = min(len(levels), int(SCAN_HIGH_M / pitch))
    segs = []
    i = lo
    while i < hi:
        if levels[i] <= threshold:
            i += 1
            continue
        s = i
        e = i
        while e + 1 < hi and levels[e + 1] > threshold:
            e += 1
        segs.append((s, e))
        i = e + 1
    if not segs:
        return []
    merged = []
    cs, ce = segs[0]
    for s, e in segs[1:]:
        if s - ce - 1 > merge:
            merged.append((cs, ce))
            cs, ce = s, e
        else:
            ce = e
    merged.append((cs, ce))
    out = []
    for s, e in merged:
        mx = max(range(s, e + 1), key=lambda k: levels[k])
        out.append(mx * pitch)
    return out


def max_in_window(levels, pitch, lo_m, hi_m):
    lo = max(0, int(lo_m / pitch))
    hi = min(len(levels), int(hi_m / pitch))
    if hi - lo < 3:
        return None, None
    mx = max(range(lo, hi), key=lambda k: levels[k])
    return mx * pitch, levels[mx]


def remove_slow_trend(values, window):
    """就地减去居中滑动平均（边界复制），与 JumperFingerprint.RemoveSlowTrend 一致。"""
    w = min(window, len(values) // 4)
    if w < 2:
        return
    n = len(values)
    left = w // 2
    smoothed = [0.0] * n
    for k in range(n):
        s = 0.0
        for j in range(w):
            idx = k - left + j
            if idx < 0:
                idx = 0
            elif idx >= n:
                idx = n - 1
            s += values[idx]
        smoothed[k] = s / w
    for k in range(n):
        values[k] -= smoothed[k]


def extract_vector(levels, pitch, start_m, end_m):
    a = int(math.floor(start_m / pitch))
    b = int(math.ceil(end_m / pitch))
    if a < 0 or b > len(levels) or b - a < 32:
        return None
    count = b - a
    raw = [0.0] * NPTS
    for k in range(NPTS):
        pos = k * (count - 1) / (NPTS - 1.0)
        i0 = int(math.floor(pos))
        i1 = min(i0 + 1, count - 1)
        frac = pos - i0
        raw[k] = levels[a + i0] * (1.0 - frac) + levels[a + i1] * frac
    remove_slow_trend(raw, MA_WINDOW)
    mean = sum(raw) / NPTS
    var = sum((v - mean) ** 2 for v in raw) / NPTS
    sd = math.sqrt(var)
    if not (sd > 1e-9):
        return None
    return array("f", [(v - mean) / sd for v in raw])


def vector_bytes(vec):
    if vec is None:
        return NAN_F32 * NPTS
    return vec.tobytes()


def vector_list(blob):
    a = array("f")
    a.frombytes(blob)
    return a


def cosine(a, b):
    if a is None or b is None or len(a) != len(b) or len(a) == 0:
        return float("nan")
    ma = sum(a) / len(a)
    mb = sum(b) / len(b)
    dot = 0.0
    na = 0.0
    nb = 0.0
    for x, y in zip(a, b):
        dx = x - ma
        dy = y - mb
        dot += dx * dy
        na += dx * dx
        nb += dy * dy
    if na <= 0 or nb <= 0:
        return float("nan")
    return dot / math.sqrt(na * nb)


def shifted_cosine(a, b, max_shift):
    if a is None or b is None or len(a) != len(b) or len(a) == 0:
        return float("nan")
    if max_shift <= 0:
        return cosine(a, b)
    limit = min(max_shift, len(a) // 4)
    best = float("nan")
    for shift in range(-limit, limit + 1):
        sa = shift if shift > 0 else 0
        sb = -shift if shift < 0 else 0
        length = len(a) - abs(shift)
        if length < 8:
            continue
        ma = sum(a[sa:sa + length]) / length
        mb = sum(b[sb:sb + length]) / length
        dot = na = nb = 0.0
        for i in range(length):
            x = a[sa + i] - ma
            y = b[sb + i] - mb
            dot += x * y
            na += x * x
            nb += y * y
        if na <= 0 or nb <= 0:
            continue
        c = dot / math.sqrt(na * nb)
        if math.isnan(best) or c > best:
            best = c
    return best


def average_vectors(vectors):
    vectors = [v for v in vectors if v is not None]
    if not vectors:
        return None
    n = len(vectors)
    acc = [0.0] * NPTS
    for v in vectors:
        for k in range(NPTS):
            acc[k] += v[k]
    mean = sum(acc) / NPTS
    var = sum((v - mean) ** 2 for v in acc) / NPTS
    sd = math.sqrt(var)
    if not (sd > 1e-9):
        return None
    return array("f", [(v - mean) / sd for v in acc])


def pairwise_min(vectors):
    vals = [v for v in vectors if v is not None]
    if len(vals) < 2:
        return float("nan")
    best = float("inf")
    for i in range(len(vals)):
        for j in range(i + 1, len(vals)):
            c = shifted_cosine(vals[i], vals[j], MAX_SHIFT)
            if not math.isnan(c) and c < best:
                best = c
    return best if math.isfinite(best) else float("nan")


def trimmed_worst_pair(vectors):
    vals = [v for v in vectors if v is not None]
    if len(vals) < 3:
        return float("nan")
    template = average_vectors(vals)
    worst = -1
    worst_cos = float("inf")
    for i, v in enumerate(vals):
        c = shifted_cosine(v, template, MAX_SHIFT)
        if not math.isnan(c) and c < worst_cos:
            worst_cos = c
            worst = i
    kept = [v for i, v in enumerate(vals) if i != worst]
    return pairwise_min(kept)


def parse_rounds(spec):
    rounds = set()
    for part in spec.split(","):
        part = part.strip()
        if not part:
            continue
        if "-" in part:
            a, b = part.split("-", 1)
            rounds.update(range(int(a), int(b) + 1))
        else:
            rounds.add(int(part))
    return sorted(rounds)


def parse_session_arg(text):
    # NAME=DIR[:ROUNDS]；ROUNDS 从最后一个冒号后解析，避免与 Windows 盘符冲突
    if "=" not in text:
        fail("--session 格式应为 NAME=DIR[:ROUNDS]：" + text)
    name, rest = text.split("=", 1)
    round_spec = "1-4"
    idx = rest.rfind(":")
    if idx > 0 and re.match(r"^[0-9][0-9,-]*$", rest[idx + 1:]):
        round_spec = rest[idx + 1:]
        rest = rest[:idx]
    return name.strip(), rest.strip(), round_spec


def load_calibration():
    if not os.path.isfile(CALIBRATION):
        fail("找不到标定文件：" + CALIBRATION)
    with open(CALIBRATION, "r", encoding="utf-8") as f:
        cfg = json.load(f)
    a = float(cfg["axis"]["a"])
    b = float(cfg["axis"]["b_m"])
    pitch = float(cfg["yin_pitch_m"])
    alpha = float(cfg["db"]["alpha"])
    return {
        "path": CALIBRATION,
        "sha256": sha256_file(CALIBRATION),
        "a": a,
        "b": b,
        "pitch": pitch,
        "alpha": alpha,
        "margin_native_db": REFERENCE_MARGIN_DB * alpha,
        "level_offset_db": float(cfg.get("level_offset_db", 0.0)),
    }


def to_native(ref_m, cal):
    return cal["a"] * ref_m + cal["b"]


def to_ref(native_m, cal):
    return (native_m - cal["b"]) / cal["a"]


def process_route(task):
    """一个 (session, round, in, out) 的 8 帧：提段、写向量、算重复性。"""
    (session, round_no, in_ch, out_ch, round_dir, out_dir, cal) = task
    pitch = cal["pitch"]
    path_dir = os.path.join(round_dir, "in%02d_out%02d" % (in_ch, out_ch))
    seg_root = os.path.join(out_dir, "vectors", session, "r%04d" % round_no)
    os.makedirs(seg_root, exist_ok=True)

    frames = sorted(f for f in os.listdir(path_dir) if re.match(r"^frame_\d+\.bin$", f))
    results = {"session": session, "round": round_no, "in": in_ch, "out": out_ch,
               "frames_found": len(frames), "rows": [], "templates": {}}

    blobs = {name: [] for name in SEGMENTS}
    vectors = {name: [] for name in SEGMENTS}
    for frame_name in frames:
        frame_no = int(frame_name[6:-4])
        levels = load_levels(os.path.join(path_dir, frame_name))
        peaks = find_peaks(levels, pitch, cal["margin_native_db"])

        anchors = {}
        for key, (lo_ref, hi_ref) in ANCHOR_WINDOWS_REF.items():
            pos, db = max_in_window(levels, pitch, to_native(lo_ref, cal), to_native(hi_ref, cal))
            anchors[key] = (pos, db)

        for seg_name, spec in SEGMENTS.items():
            anchor = anchors[spec["anchor"]]
            near = anchors[spec["near"]]
            row = {
                "session": session, "round": round_no, "in_ch": in_ch, "out_ch": out_ch,
                "frame": frame_no, "seg_type": seg_name, "valid": 0, "error": "",
                "peak_count": len(peaks),
                "anchor": spec["anchor"], "near": spec["near"],
                "near_pos_native_m": "", "near_pos_ref_m": "", "near_db": "",
                "anchor_pos_native_m": "", "anchor_pos_ref_m": "", "anchor_db": "",
                "span_native_m": "", "span_ref_m": "",
                "seg_median_db": "", "prominence_db": "",
                "vector_file": "", "vector_index": frame_no,
            }
            blob = NAN_F32 * NPTS
            if anchor[0] is None or near[0] is None:
                row["error"] = "锚点窗口内无峰"
                blobs[seg_name].append(blob)
                vectors[seg_name].append(None)
                results["rows"].append(row)
                continue

            span_native = anchor[0] - near[0]
            span_ref = span_native / cal["a"]
            start_m = anchor[0] - spec["back_m"]
            end_m = anchor[0] - spec["guard_m"]
            row.update({
                "near_pos_native_m": "%.6f" % near[0],
                "near_pos_ref_m": "%.6f" % to_ref(near[0], cal),
                "near_db": "%.2f" % near[1],
                "anchor_pos_native_m": "%.6f" % anchor[0],
                "anchor_pos_ref_m": "%.6f" % to_ref(anchor[0], cal),
                "anchor_db": "%.2f" % anchor[1],
                "span_native_m": "%.6f" % span_native,
                "span_ref_m": "%.6f" % span_ref,
            })

            lo, hi = spec["span_ref"]
            if not (lo <= span_ref <= hi):
                row["error"] = "跨距 %.3f m 超出 [%.1f, %.1f]" % (span_ref, lo, hi)
            elif start_m <= near[0] + 0.03:
                row["error"] = "段起点越过近端峰"
            else:
                vec = extract_vector(levels, pitch, start_m, end_m)
                if vec is None:
                    row["error"] = "段提取失败"
                else:
                    a_idx = int(math.floor(start_m / pitch))
                    b_idx = int(math.ceil(end_m / pitch))
                    body = levels[a_idx:b_idx]
                    body_med = median(body)
                    prominence = anchor[1] - body_med
                    row.update({
                        "valid": 1,
                        "seg_median_db": "%.2f" % body_med,
                        "prominence_db": "%.2f" % prominence,
                        "vector_file": os.path.join("vectors", session, "r%04d" % round_no,
                                                    "in%02d_out%02d_%s.f32" % (in_ch, out_ch, seg_name)).replace("\\", "/"),
                    })
                    blob = vec.tobytes()
                    vectors[seg_name].append(vec)
                    blobs[seg_name].append(blob)
                    results["rows"].append(row)
                    continue
            blobs[seg_name].append(blob)
            vectors[seg_name].append(None)
            results["rows"].append(row)

    for seg_name in SEGMENTS:
        path = os.path.join(seg_root, "in%02d_out%02d_%s.f32" % (in_ch, out_ch, seg_name))
        with open(path, "wb") as f:
            for blob in blobs[seg_name]:
                f.write(blob)
        results["templates"][seg_name] = {
            "vector_file": path,
            "blob": vector_bytes(average_vectors(vectors[seg_name])),
            "valid": sum(1 for v in vectors[seg_name] if v is not None),
            "half_cos": float("nan"),
            "trimmed_worst": trimmed_worst_pair(vectors[seg_name]),
            "worst_pair": pairwise_min(vectors[seg_name]),
        }
        valid = [v for v in vectors[seg_name] if v is not None]
        if len(valid) >= 4:
            half = len(valid) // 2
            results["templates"][seg_name]["half_cos"] = shifted_cosine(
                average_vectors(valid[:half]), average_vectors(valid[half:]), MAX_SHIFT)

    return results


def write_csv(path, rows, fields):
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader()
        for row in rows:
            w.writerow(row)


def median_of(values):
    vals = [v for v in values if v is not None and not (isinstance(v, float) and math.isnan(v))]
    return statistics.median(vals) if vals else float("nan")


def main():
    parser = argparse.ArgumentParser(description="抽取 S2 / OUT 跳线段数据集")
    parser.add_argument("--out", default=os.path.join(ROOT, "devices", "yinxun2", "capture",
                                                      "jumper_segments_20261118"))
    parser.add_argument("--session", action="append", default=None,
                        help="NAME=DIR[:ROUNDS]，可重复；不给则用默认两场")
    parser.add_argument("--jobs", type=int, default=min(16, max(1, (os.cpu_count() or 4) - 2)))
    args = parser.parse_args()

    out_dir = os.path.abspath(args.out)
    if os.path.isdir(out_dir) and os.listdir(out_dir):
        fail("输出目录非空，请换目录或先清理：" + out_dir)
    os.makedirs(out_dir, exist_ok=True)

    cal = load_calibration()
    sessions = []
    for text in (args.session or []):
        name, path, rounds = parse_session_arg(text)
        sessions.append((name, path, rounds))
    if not sessions:
        sessions = DEFAULT_SESSIONS

    tasks = []
    session_meta = []
    for name, path, rounds_spec in sessions:
        root = os.path.abspath(path if os.path.isabs(path) else os.path.join(ROOT, path))
        if not os.path.isdir(root):
            fail("找不到采集目录：" + root)
        rounds = parse_rounds(rounds_spec)
        meta = {"name": name, "path": root, "rounds": rounds, "round_info": []}
        for r in rounds:
            rd = os.path.join(root, "round_%04d" % r)
            if not os.path.isdir(rd):
                fail("找不到轮目录：" + rd)
            paths = sorted(d for d in os.listdir(rd) if re.match(r"^in\d\d_out\d\d$", d))
            frames = sum(len([f for f in os.listdir(os.path.join(rd, p)) if f.endswith(".bin")]) for p in paths)
            meta["round_info"].append({"round": r, "paths": len(paths), "frames": frames,
                                       "mtime": time.strftime("%Y-%m-%d %H:%M:%S",
                                                              time.localtime(os.path.getmtime(rd)))})
            for p in paths:
                m = re.match(r"^in(\d\d)_out(\d\d)$", p)
                tasks.append((name, r, int(m.group(1)), int(m.group(2)), rd, out_dir, cal))
        frames_csv = os.path.join(root, "frames.csv")
        if os.path.isfile(frames_csv):
            meta["frames_csv_sha256"] = sha256_file(frames_csv)
        session_meta.append(meta)

    # 预建向量目录，避免多进程同时 makedirs 竞争
    for name, r in sorted({(t[0], t[1]) for t in tasks}):
        os.makedirs(os.path.join(out_dir, "vectors", name, "r%04d" % r), exist_ok=True)

    print("会话 %d，任务 %d，进程 %d" % (len(sessions), len(tasks), args.jobs))
    started = time.time()
    results = []
    with mp.Pool(processes=args.jobs) as pool:
        for i, res in enumerate(pool.imap_unordered(process_route, tasks, chunksize=1), 1):
            results.append(res)
            if i % 32 == 0 or i == len(tasks):
                print("  完成 %d/%d  %.0f s" % (i, len(tasks), time.time() - started))

    # ---------- 明细 ----------
    rows = []
    for res in sorted(results, key=lambda r: (r["session"], r["round"], r["in"], r["out"])):
        rows.extend(res["rows"])
    fields = ["session", "round", "in_ch", "out_ch", "frame", "seg_type", "valid", "error",
              "peak_count", "anchor", "near",
              "near_pos_native_m", "near_pos_ref_m", "near_db",
              "anchor_pos_native_m", "anchor_pos_ref_m", "anchor_db",
              "span_native_m", "span_ref_m", "seg_median_db", "prominence_db",
              "vector_file", "vector_index"]
    write_csv(os.path.join(out_dir, "segments.csv"), rows, fields)

    # ---------- 每路线汇总 ----------
    route_rows = []
    templates = {}
    for res in sorted(results, key=lambda r: (r["session"], r["round"], r["in"], r["out"])):
        for seg_name in SEGMENTS:
            t = res["templates"][seg_name]
            valid = t["valid"]
            note = []
            if valid < MIN_TEMPLATE_FRAMES:
                note.append("有效帧 %d/%d" % (valid, res["frames_found"]))
            sub = [r for r in res["rows"] if r["seg_type"] == seg_name]
            low = [r for r in sub if r["prominence_db"] not in ("",) and float(r["prominence_db"]) < MIN_PROMINENCE_DB]
            if low:
                note.append("显著度<%.0f dB 的帧 %d" % (MIN_PROMINENCE_DB, len(low)))
            odd = [r for r in sub if r["peak_count"] != 8]
            if odd:
                note.append("峰数≠8 的帧 %d" % len(odd))
            if not math.isnan(t["trimmed_worst"]) and t["trimmed_worst"] < 0.08:
                note.append("帧间一致性 %.3f<0.08（段纹理信噪比受限）" % t["trimmed_worst"])
            spans = [float(r["span_ref_m"]) for r in sub if r["span_ref_m"] != ""]
            route_rows.append({
                "session": res["session"], "round": res["round"],
                "in_ch": res["in"], "out_ch": res["out"], "seg_type": seg_name,
                "frames_found": res["frames_found"], "valid_frames": valid,
                "half_cos": "%.4f" % t["half_cos"] if not math.isnan(t["half_cos"]) else "",
                "trimmed_worst_pair": "%.4f" % t["trimmed_worst"] if not math.isnan(t["trimmed_worst"]) else "",
                "worst_pair": "%.4f" % t["worst_pair"] if not math.isnan(t["worst_pair"]) else "",
                "span_ref_median_m": "%.6f" % statistics.median(spans) if spans else "",
                "quality_note": "; ".join(note),
            })
            if valid >= MIN_TEMPLATE_FRAMES:
                templates[(res["session"], res["round"], res["in"], res["out"], seg_name)] = vector_list(t["blob"])
    write_csv(os.path.join(out_dir, "routes.csv"), route_rows,
              ["session", "round", "in_ch", "out_ch", "seg_type", "frames_found", "valid_frames",
               "half_cos", "trimmed_worst_pair", "worst_pair", "span_ref_median_m", "quality_note"])

    # ---------- 汇总 ----------
    session_names = [m["name"] for m in session_meta]
    summary = {"sessions": session_meta, "calibration": {k: cal[k] for k in ("path", "sha256", "a", "b", "pitch", "alpha", "margin_native_db")},
               "parameters": {"npts": NPTS, "ma_window": MA_WINDOW, "max_shift": MAX_SHIFT,
                              "scan_low_m": SCAN_LOW_M, "scan_high_m": SCAN_HIGH_M,
                              "anchor_windows_ref": ANCHOR_WINDOWS_REF,
                              "segments": SEGMENTS,
                              "min_prominence_db": MIN_PROMINENCE_DB,
                              "min_template_frames": MIN_TEMPLATE_FRAMES},
               "counts": {}, "within_session": {}, "cross_session": {}, "lengths": {}}

    for s in session_names:
        sub = [r for r in rows if r["session"] == s]
        summary["counts"][s] = {
            "frames": len(sub) // len(SEGMENTS),
            "valid_S2": sum(1 for r in sub if r["seg_type"] == "S2" and r["valid"] == 1),
            "valid_OUT": sum(1 for r in sub if r["seg_type"] == "OUT" and r["valid"] == 1),
            "peak_count_not_8": sum(1 for r in sub if r["seg_type"] == "S2" and r["peak_count"] != 8),
        }

    def average_template(session, in_ch, out_ch, seg):
        vals = [templates[(session, r, in_ch, out_ch, seg)]
                for r in sorted({k[1] for k in templates if k[0] == session})
                if (session, r, in_ch, out_ch, seg) in templates]
        return average_vectors(vals)

    # 会话内：同源/异源 + 长度
    for s in session_names:
        dates = sorted({k[1] for k in templates if k[0] == s})
        s2_t = {(i, j): average_template(s, i, j, "S2") for i in range(1, 9) for j in range(1, 9)}
        out_t = {(i, j): average_template(s, i, j, "OUT") for i in range(1, 9) for j in range(1, 9)}
        half_s2 = [float(r["half_cos"]) for r in route_rows
                   if r["session"] == s and r["seg_type"] == "S2" and r["half_cos"]]
        half_out = [float(r["half_cos"]) for r in route_rows
                    if r["session"] == s and r["seg_type"] == "OUT" and r["half_cos"]]
        summary["within_session"][s] = {
            "rounds": len(dates),
            "half_cos_median_S2": median_of(half_s2),
            "half_cos_median_OUT": median_of(half_out),
            "S2_same_identity_median": median_of([
                shifted_cosine(s2_t[(i, j1)], s2_t[(i, j2)], MAX_SHIFT)
                for i in range(1, 9) for j1 in range(1, 9) for j2 in range(j1 + 1, 9)]),
            "S2_different_identity_median": median_of([
                shifted_cosine(s2_t[(i1, j)], s2_t[(i2, j)], MAX_SHIFT)
                for j in range(1, 9) for i1 in range(1, 9) for i2 in range(i1 + 1, 9)]),
            "OUT_same_identity_median": median_of([
                shifted_cosine(out_t[(i1, j)], out_t[(i2, j)], MAX_SHIFT)
                for j in range(1, 9) for i1 in range(1, 9) for i2 in range(i1 + 1, 9)]),
            "OUT_different_identity_median": median_of([
                shifted_cosine(out_t[(i, j1)], out_t[(i, j2)], MAX_SHIFT)
                for i in range(1, 9) for j1 in range(1, 9) for j2 in range(j1 + 1, 9)]),
        }
        # 长度
        seg_rows = [r for r in rows if r["session"] == s and r["seg_type"] == "S2" and r["span_ref_m"] != ""]
        per_in = {}
        for i in range(1, 9):
            vals = [float(r["span_ref_m"]) for r in seg_rows if r["in_ch"] == i]
            per_in["IN%d" % i] = {"median_m": statistics.median(vals), "min_m": min(vals), "max_m": max(vals)} if vals else None
        seg_rows = [r for r in rows if r["session"] == s and r["seg_type"] == "OUT" and r["span_ref_m"] != ""]
        per_out = {}
        for j in range(1, 9):
            vals = [float(r["span_ref_m"]) for r in seg_rows if r["out_ch"] == j]
            per_out["OUT%d" % j] = {"median_m": statistics.median(vals), "min_m": min(vals), "max_m": max(vals)} if vals else None
        summary["lengths"][s] = {"S2_by_in": per_in, "OUT_by_out": per_out}

    # 跨会话：同一物理路径（i,j 相同）的模板相似度
    if len(session_names) >= 2:
        a, b = session_names[0], session_names[1]
        rounds_a = sorted({k[1] for k in templates if k[0] == a})
        rounds_b = sorted({k[1] for k in templates if k[0] == b})
        for seg in ("S2", "OUT"):
            vals = []
            for i in range(1, 9):
                for j in range(1, 9):
                    ta = average_template(a, i, j, seg)
                    tb = average_template(b, i, j, seg)
                    c = shifted_cosine(ta, tb, MAX_SHIFT)
                    if not math.isnan(c):
                        vals.append(c)
            summary["cross_session"]["%s_%s_vs_%s_same_path" % (seg, a, b)] = {
                "median": median_of(vals), "min": min(vals) if vals else float("nan"),
                "max": max(vals) if vals else float("nan"), "n": len(vals)}

            # 单轮（8 帧）模板：任意轮组合的同一路径相似度 + 跨会话 rank-1
            single = []
            for i in range(1, 9):
                for j in range(1, 9):
                    for ra in rounds_a:
                        for rb in rounds_b:
                            c = shifted_cosine(templates.get((a, ra, i, j, seg)),
                                               templates.get((b, rb, i, j, seg)), MAX_SHIFT)
                            if not math.isnan(c):
                                single.append(c)
            summary["cross_session"]["8frame_%s_%s_vs_%s_same_path" % (seg, a, b)] = {
                "median": median_of(single), "min": min(single) if single else float("nan"),
                "max": max(single) if single else float("nan"), "n": len(single)}

            correct = 0
            margins = []
            for i in range(1, 9):
                for j in range(1, 9):
                    probe = templates.get((b, rounds_b[0], i, j, seg))
                    if probe is None:
                        continue
                    ranked = []
                    if seg == "S2":
                        for k in range(1, 9):
                            c = shifted_cosine(probe, templates.get((a, rounds_a[0], k, j, seg)), MAX_SHIFT)
                            if not math.isnan(c):
                                ranked.append((c, k))
                    else:
                        for k in range(1, 9):
                            c = shifted_cosine(probe, templates.get((a, rounds_a[0], i, k, seg)), MAX_SHIFT)
                            if not math.isnan(c):
                                ranked.append((c, k))
                    if not ranked:
                        continue
                    ranked.sort(reverse=True)
                    target = i if seg == "S2" else j
                    if ranked[0][1] == target:
                        correct += 1
                    if len(ranked) > 1:
                        margins.append(ranked[0][0] - ranked[1][0])
            summary["cross_session"]["rank1_8frame_%s" % seg] = {
                "correct": correct, "total": 64, "margin_median": median_of(margins)}

    summary["elapsed_s"] = round(time.time() - started, 1)
    summary["output_dir"] = out_dir
    with open(os.path.join(out_dir, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    # 人读摘要
    lines = []
    lines.append("跳线段数据集  %s" % time.strftime("%Y-%m-%d %H:%M:%S"))
    lines.append("输出：%s" % out_dir)
    lines.append("标定：a=%.9f b=%.6f pitch=%.7f α=%.4f margin_native=%.2f dB"
                 % (cal["a"], cal["b"], cal["pitch"], cal["alpha"], cal["margin_native_db"]))
    lines.append("")
    for s in session_names:
        c = summary["counts"][s]
        w = summary["within_session"][s]
        sess = next(m for m in session_meta if m["name"] == s)
        lines.append("[%s] 轮 %s 帧 %d  S2有效 %d  OUT有效 %d  峰数≠8 %d"
                     % (s, sess["rounds"], c["frames"], c["valid_S2"], c["valid_OUT"], c["peak_count_not_8"]))
        lines.append("  分半 repeat 中位：S2 %.3f  OUT %.3f"
                     % (w["half_cos_median_S2"], w["half_cos_median_OUT"]))
        lines.append("  S2  同源 %.3f  异源 %.3f" % (w["S2_same_identity_median"], w["S2_different_identity_median"]))
        lines.append("  OUT 同源 %.3f  异源 %.3f" % (w["OUT_same_identity_median"], w["OUT_different_identity_median"]))
        s2_len = summary["lengths"][s]["S2_by_in"]
        out_len = summary["lengths"][s]["OUT_by_out"]
        lines.append("  S2 长度（参考系）：" + "  ".join(
            "IN%d %.4f" % (i, s2_len["IN%d" % i]["median_m"]) for i in range(1, 9)
            if s2_len.get("IN%d" % i)))
        lines.append("  OUT 长度（参考系）：" + "  ".join(
            "OUT%d %.4f" % (j, out_len["OUT%d" % j]["median_m"]) for j in range(1, 9)
            if out_len.get("OUT%d" % j)))
    if "cross_session" in summary and summary["cross_session"]:
        lines.append("")
        for k, v in summary["cross_session"].items():
            if "correct" in v:
                lines.append("%s：%d/%d  裕量中位 %.3f" % (k, v["correct"], v["total"], v["margin_median"]))
            else:
                lines.append("%s：中位 %.3f  最小 %.3f  最大 %.3f  n=%d"
                             % (k, v["median"], v["min"], v["max"], v["n"]))
    lines.append("")
    lines.append("耗时 %.1f s" % summary["elapsed_s"])
    with open(os.path.join(out_dir, "summary.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))

    # ---------- 清单 ----------
    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump({"created": time.strftime("%Y-%m-%dT%H:%M:%S"),
                   "script": os.path.relpath(os.path.abspath(__file__), ROOT).replace("\\", "/"),
                   "sessions": session_meta, "calibration": summary["calibration"],
                   "parameters": summary["parameters"],
                   "vector_format": "little-endian float32, %d per frame, frame-major, NaN = invalid" % NPTS,
                   "counts": summary["counts"]}, f, ensure_ascii=False, indent=2)

    files = []
    for base, _, names in os.walk(out_dir):
        for name in sorted(names):
            if name == "files.csv":
                continue
            p = os.path.join(base, name)
            files.append({"path": os.path.relpath(p, out_dir).replace("\\", "/"),
                          "bytes": os.path.getsize(p), "sha256": sha256_file(p)})
    files.sort(key=lambda x: x["path"])
    write_csv(os.path.join(out_dir, "files.csv"), files, ["path", "bytes", "sha256"])
    print("清单 files.csv %d 个文件" % len(files))
    return 0


if __name__ == "__main__":
    sys.exit(main())
