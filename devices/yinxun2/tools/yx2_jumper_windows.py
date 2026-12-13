# -*- coding: utf-8 -*-
"""按“远端剔除 5 mm，往前取 2048 个原生点”的格式抽跳线样本。

与 yx2_jumper_segments.py 的区别：
  - 不再按物理长度重采样到 2048 点，而是直接取 2048 个原生采样点；
  - 锚点（S2=P4，OUT=P8）后撤 5 mm 作为第一段末端，再按 stride 往前切；
  - 2 m 跳线自然得到 2 段（1 m 跳线 1 段），同一根跳线可以有多段样本。

运行：
  python devices/yinxun2/tools/yx2_jumper_windows.py
  python devices/yinxun2/tools/yx2_jumper_windows.py --out <dir> --jobs 16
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

SCAN_LOW_M = 1.5
SCAN_HIGH_M = 14.0
REFERENCE_MARGIN_DB = 22.0
MERGE_GAP_M = 0.00925
MA_WINDOW = 4
MAX_SHIFT = 2
MIN_PROMINENCE_DB = 25.0

ANCHOR_WINDOWS_REF = {
    "P3": (3.30, 3.60),
    "P4": (5.40, 5.68),
    "P7": (9.75, 10.55),
    "P8": (10.80, 12.75),
}

SEGMENTS = {
    "S2": {"anchor": "P4", "near": "P3", "span_ref": (1.9, 2.3)},
    "OUT": {"anchor": "P8", "near": "P7", "span_ref": (0.9, 2.3)},
}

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


def find_peaks(levels, pitch, margin_db):
    merge = int(round(MERGE_GAP_M / pitch))
    threshold = statistics.median(levels) + margin_db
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
    merged = []
    if segs:
        cs, ce = segs[0]
        for s, e in segs[1:]:
            if s - ce - 1 > merge:
                merged.append((cs, ce))
                cs, ce = s, e
            else:
                ce = e
        merged.append((cs, ce))
    return [max(range(s, e + 1), key=lambda k: levels[k]) * pitch for s, e in merged]


def max_in_window(levels, pitch, lo_m, hi_m):
    lo = max(0, int(lo_m / pitch))
    hi = min(len(levels), int(hi_m / pitch))
    if hi - lo < 3:
        return None, None
    mx = max(range(lo, hi), key=lambda k: levels[k])
    return mx * pitch, levels[mx]


def remove_slow_trend(values, window):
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


def normalize(values):
    n = len(values)
    mean = sum(values) / n
    var = sum((v - mean) ** 2 for v in values) / n
    sd = math.sqrt(var)
    if not (sd > 1e-9):
        return None
    return array("f", [(v - mean) / sd for v in values])


def window_vector(levels, start_idx, points):
    if start_idx < 0 or start_idx + points > len(levels):
        return None
    raw = list(levels[start_idx:start_idx + points])
    remove_slow_trend(raw, MA_WINDOW)
    return normalize(raw)


def average_vectors(vectors):
    vectors = [v for v in vectors if v is not None]
    if not vectors:
        return None
    n = len(vectors)
    acc = [0.0] * len(vectors[0])
    for v in vectors:
        for k in range(len(v)):
            acc[k] += v[k]
    return normalize(acc)


def shifted_cosine(a, b, max_shift):
    if a is None or b is None or len(a) != len(b) or len(a) == 0:
        return float("nan")
    best = float("nan")
    limit = min(max_shift, len(a) // 4)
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
    return pairwise_min([v for i, v in enumerate(vals) if i != worst])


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
    return {
        "path": CALIBRATION,
        "sha256": sha256_file(CALIBRATION),
        "a": float(cfg["axis"]["a"]),
        "b": float(cfg["axis"]["b_m"]),
        "pitch": float(cfg["yin_pitch_m"]),
        "alpha": float(cfg["db"]["alpha"]),
        "margin_native_db": REFERENCE_MARGIN_DB * float(cfg["db"]["alpha"]),
    }


def to_native(ref_m, cal):
    return cal["a"] * ref_m + cal["b"]


def to_ref(native_m, cal):
    return (native_m - cal["b"]) / cal["a"]


def process_route(task):
    (session, round_no, in_ch, out_ch, round_dir, out_dir, cal, guard_m, near_guard_m,
     points, stride, wins_per_seg) = task
    pitch = cal["pitch"]
    path_dir = os.path.join(round_dir, "in%02d_out%02d" % (in_ch, out_ch))
    seg_root = os.path.join(out_dir, "vectors", session, "r%04d" % round_no)
    os.makedirs(seg_root, exist_ok=True)
    frames = sorted(f for f in os.listdir(path_dir) if re.match(r"^frame_\d+\.bin$", f))

    rows = []
    templates = {}
    stats = {}
    for seg_name, spec in SEGMENTS.items():
        blobs = []
        vectors = []
        frames_with_windows = 0
        win_counts = []
        for frame_name in frames:
            frame_no = int(frame_name[6:-4])
            levels = load_levels(os.path.join(path_dir, frame_name))
            peaks = find_peaks(levels, pitch, cal["margin_native_db"])
            anchor_pos, anchor_db = max_in_window(
                levels, pitch, to_native(ANCHOR_WINDOWS_REF[spec["anchor"]][0], cal),
                to_native(ANCHOR_WINDOWS_REF[spec["anchor"]][1], cal))
            near_pos, near_db = max_in_window(
                levels, pitch, to_native(ANCHOR_WINDOWS_REF[spec["near"]][0], cal),
                to_native(ANCHOR_WINDOWS_REF[spec["near"]][1], cal))

            base = {
                "session": session, "round": round_no, "in_ch": in_ch, "out_ch": out_ch,
                "frame": frame_no, "seg_type": seg_name, "anchor": spec["anchor"],
                "near": spec["near"], "peak_count": len(peaks),
                "anchor_pos_native_m": "", "anchor_pos_ref_m": "", "anchor_db": "",
                "near_pos_native_m": "", "near_pos_ref_m": "", "near_db": "",
                "span_native_m": "", "span_ref_m": "",
            }
            if anchor_pos is None or near_pos is None:
                rows.append(dict(base, window=-1, valid=0, error="锚点窗口内无峰",
                                 win_start_native_m="", win_start_ref_m="",
                                 win_end_native_m="", win_end_ref_m="",
                                 offset_from_anchor_m="", seg_median_db="", prominence_db="",
                                 vector_file="", vector_index=-1, window_points=points))
                continue
            base.update({
                "anchor_pos_native_m": "%.6f" % anchor_pos,
                "anchor_pos_ref_m": "%.6f" % to_ref(anchor_pos, cal),
                "anchor_db": "%.2f" % anchor_db,
                "near_pos_native_m": "%.6f" % near_pos,
                "near_pos_ref_m": "%.6f" % to_ref(near_pos, cal),
                "near_db": "%.2f" % near_db,
                "span_native_m": "%.6f" % (anchor_pos - near_pos),
                "span_ref_m": "%.6f" % ((anchor_pos - near_pos) / cal["a"]),
            })
            span_ref = (anchor_pos - near_pos) / cal["a"]
            lo, hi = spec["span_ref"]
            if not (lo <= span_ref <= hi):
                rows.append(dict(base, window=-1, valid=0,
                                 error="跨距 %.3f m 超出 [%.1f, %.1f]" % (span_ref, lo, hi),
                                 win_start_native_m="", win_start_ref_m="",
                                 win_end_native_m="", win_end_ref_m="",
                                 offset_from_anchor_m="", seg_median_db="", prominence_db="",
                                 vector_file="", vector_index=-1, window_points=points))
                continue

            end_m = anchor_pos - guard_m
            near_limit = near_pos + near_guard_m
            avail = end_m - near_limit
            if wins_per_seg > 1 and avail > points * pitch:
                step_m = (avail - points * pitch) / (wins_per_seg - 1)
            else:
                step_m = stride * pitch
            k = 0
            while True:
                if wins_per_seg > 0 and k >= wins_per_seg:
                    break
                start_m = end_m - points * pitch
                if start_m < near_limit - 1e-6:
                    break
                if start_m < 0:
                    break
                vec = window_vector(levels, int(round(start_m / pitch)), points)
                if vec is None:
                    rows.append(dict(base, window=k, valid=0, error="窗口提取失败",
                                     win_start_native_m="%.6f" % start_m,
                                     win_start_ref_m="%.6f" % to_ref(start_m, cal),
                                     win_end_native_m="%.6f" % end_m,
                                     win_end_ref_m="%.6f" % to_ref(end_m, cal),
                                     offset_from_anchor_m="%.6f" % (anchor_pos - end_m),
                                     seg_median_db="", prominence_db="",
                                     vector_file="", vector_index=-1, window_points=points))
                else:
                    a_idx = int(round(start_m / pitch))
                    b_idx = a_idx + points
                    body = levels[a_idx:b_idx]
                    body_med = statistics.median(body)
                    rows.append(dict(base, window=k, valid=1, error="",
                                     win_start_native_m="%.6f" % start_m,
                                     win_start_ref_m="%.6f" % to_ref(start_m, cal),
                                     win_end_native_m="%.6f" % end_m,
                                     win_end_ref_m="%.6f" % to_ref(end_m, cal),
                                     offset_from_anchor_m="%.6f" % (anchor_pos - end_m),
                                     seg_median_db="%.2f" % body_med,
                                     prominence_db="%.2f" % (anchor_db - body_med),
                                     vector_file="", vector_index=len(vectors),
                                     window_points=points))
                    vectors.append(vec)
                    blobs.append(vec.tobytes())
                k += 1
                end_m -= step_m
            frames_with_windows += 1 if k > 0 else 0
            win_counts.append(k)

        path = os.path.join(seg_root, "in%02d_out%02d_%s.f32" % (in_ch, out_ch, seg_name))
        with open(path, "wb") as f:
            for blob in blobs:
                f.write(blob)
        for row in rows:
            if row["seg_type"] == seg_name and row["valid"] == 1:
                row["vector_file"] = os.path.relpath(path, out_dir).replace("\\", "/")
        templates[seg_name] = {
            "vector_file": path,
            "valid": len(vectors),
            "template": average_vectors(vectors),
            "half_cos": (shifted_cosine(average_vectors(vectors[:len(vectors) // 2]),
                                        average_vectors(vectors[len(vectors) // 2:]), MAX_SHIFT)
                         if len(vectors) >= 4 else float("nan")),
            "trimmed_worst": trimmed_worst_pair(vectors),
            "worst_pair": pairwise_min(vectors),
        }
        stats[seg_name] = {"frames": len(frames), "frames_with_windows": frames_with_windows,
                           "windows_total": len(vectors),
                           "windows_per_frame_min": min(win_counts) if win_counts else 0,
                           "windows_per_frame_max": max(win_counts) if win_counts else 0}
    return {"session": session, "round": round_no, "in": in_ch, "out": out_ch,
            "rows": rows, "templates": templates, "stats": stats}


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
    parser = argparse.ArgumentParser(description="按 2048 原生点的窗口格式抽跳线样本")
    parser.add_argument("--out", default=os.path.join(ROOT, "devices", "yinxun2", "capture",
                                                      "jumper_windows_20261118"))
    parser.add_argument("--session", action="append", default=None)
    parser.add_argument("--jobs", type=int, default=min(16, max(1, (os.cpu_count() or 4) - 2)))
    parser.add_argument("--guard-mm", type=float, default=5.0)
    parser.add_argument("--near-guard-mm", type=float, default=5.0)
    parser.add_argument("--window-points", type=int, default=2048)
    parser.add_argument("--stride-points", type=int, default=2048)
    parser.add_argument("--windows-per-segment", type=int, default=0,
                        help=">1 时在该段可用长度内滚动取定数窗口（步长自动计算），0 表示按 stride 不重叠")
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

    guard_m = args.guard_mm / 1000.0
    near_guard_m = args.near_guard_mm / 1000.0
    tasks = []
    session_meta = []
    for name, path, rounds_spec in sessions:
        root = os.path.abspath(path if os.path.isabs(path) else os.path.join(ROOT, path))
        if not os.path.isdir(root):
            fail("找不到采集目录：" + root)
        rounds = parse_rounds(rounds_spec)
        meta = {"name": name, "path": root, "rounds": rounds, "round_info": []}
        for r in rounds:
            rd = None
            for candidate in ("round_%04d" % r, "r%d" % r):
                if os.path.isdir(os.path.join(root, candidate)):
                    rd = os.path.join(root, candidate)
                    break
            if rd is None and r == 1 and any(
                    re.match(r"^in\d\d_out\d\d$", d) for d in os.listdir(root)):
                rd = root  # 单轮采集：路由目录直接位于会话目录下
            if rd is None:
                fail("找不到轮目录：" + os.path.join(root, "round_%04d" % r))
            paths = sorted(d for d in os.listdir(rd) if re.match(r"^in\d\d_out\d\d$", d))
            frames = sum(len([f for f in os.listdir(os.path.join(rd, p)) if f.endswith(".bin")])
                         for p in paths)
            meta["round_info"].append({"round": r, "paths": len(paths), "frames": frames,
                                       "mtime": time.strftime("%Y-%m-%d %H:%M:%S",
                                                              time.localtime(os.path.getmtime(rd)))})
            for p in paths:
                m = re.match(r"^in(\d\d)_out(\d\d)$", p)
                tasks.append((name, r, int(m.group(1)), int(m.group(2)), rd, out_dir, cal,
                              guard_m, near_guard_m, args.window_points, args.stride_points,
                              args.windows_per_segment))
        frames_csv = os.path.join(root, "frames.csv")
        if os.path.isfile(frames_csv):
            meta["frames_csv_sha256"] = sha256_file(frames_csv)
        session_meta.append(meta)

    for name, r in sorted({(t[0], t[1]) for t in tasks}):
        os.makedirs(os.path.join(out_dir, "vectors", name, "r%04d" % r), exist_ok=True)

    print("会话 %d，任务 %d，进程 %d；窗口 %d 点（%.3f m），guard %.0f mm，stride %d 点"
          % (len(sessions), len(tasks), args.jobs, args.window_points,
             args.window_points * cal["pitch"], args.guard_mm, args.stride_points))
    started = time.time()
    results = []
    with mp.Pool(processes=args.jobs) as pool:
        for i, res in enumerate(pool.imap_unordered(process_route, tasks, chunksize=1), 1):
            results.append(res)
            if i % 32 == 0 or i == len(tasks):
                print("  完成 %d/%d  %.0f s" % (i, len(tasks), time.time() - started))

    rows = []
    for res in sorted(results, key=lambda r: (r["session"], r["round"], r["in"], r["out"])):
        rows.extend(res["rows"])
    fields = ["session", "round", "in_ch", "out_ch", "frame", "seg_type", "window", "valid", "error",
              "peak_count", "anchor", "near",
              "anchor_pos_native_m", "anchor_pos_ref_m", "anchor_db",
              "near_pos_native_m", "near_pos_ref_m", "near_db",
              "span_native_m", "span_ref_m",
              "win_start_native_m", "win_start_ref_m", "win_end_native_m", "win_end_ref_m",
              "offset_from_anchor_m", "seg_median_db", "prominence_db",
              "vector_file", "vector_index", "window_points"]
    write_csv(os.path.join(out_dir, "segments.csv"), rows, fields)

    route_rows = []
    templates = {}
    for res in sorted(results, key=lambda r: (r["session"], r["round"], r["in"], r["out"])):
        for seg_name in SEGMENTS:
            t = res["templates"][seg_name]
            note = []
            if t["valid"] == 0:
                note.append("无有效窗口")
            if not math.isnan(t["trimmed_worst"]) and t["trimmed_worst"] < 0.08:
                note.append("帧间一致性 %.3f<0.08" % t["trimmed_worst"])
            route_rows.append({
                "session": res["session"], "round": res["round"],
                "in_ch": res["in"], "out_ch": res["out"], "seg_type": seg_name,
                "frames_found": res["stats"][seg_name]["frames"],
                "frames_with_windows": res["stats"][seg_name]["frames_with_windows"],
                "windows_total": res["stats"][seg_name]["windows_total"],
                "windows_per_frame_min": res["stats"][seg_name]["windows_per_frame_min"],
                "windows_per_frame_max": res["stats"][seg_name]["windows_per_frame_max"],
                "half_cos": "%.4f" % t["half_cos"] if not math.isnan(t["half_cos"]) else "",
                "trimmed_worst_pair": "%.4f" % t["trimmed_worst"] if not math.isnan(t["trimmed_worst"]) else "",
                "worst_pair": "%.4f" % t["worst_pair"] if not math.isnan(t["worst_pair"]) else "",
                "quality_note": "; ".join(note),
            })
            if t["template"] is not None:
                templates[(res["session"], res["round"], res["in"], res["out"], seg_name)] = t["template"]
    write_csv(os.path.join(out_dir, "routes.csv"), route_rows,
              ["session", "round", "in_ch", "out_ch", "seg_type", "frames_found",
               "frames_with_windows", "windows_total", "windows_per_frame_min",
               "windows_per_frame_max", "half_cos", "trimmed_worst_pair", "worst_pair",
               "quality_note"])

    session_names = [m["name"] for m in session_meta]
    summary = {
        "sessions": session_meta,
        "calibration": {k: cal[k] for k in ("path", "sha256", "a", "b", "pitch", "alpha",
                                            "margin_native_db")},
        "parameters": {"window_points": args.window_points,
                       "window_length_native_m": args.window_points * cal["pitch"],
                       "window_length_ref_m": args.window_points * cal["pitch"] / cal["a"],
                       "guard_mm": args.guard_mm, "near_guard_mm": args.near_guard_mm,
                       "stride_points": args.stride_points,
                       "windows_per_segment": args.windows_per_segment,
                       "ma_window": MA_WINDOW, "max_shift": MAX_SHIFT,
                       "anchor_windows_ref": ANCHOR_WINDOWS_REF, "segments": SEGMENTS},
        "counts": {}, "within_session": {}, "cross_session": {},
    }
    for s in session_names:
        sub = [r for r in rows if r["session"] == s and r["valid"] == 1]
        def per_frame_counts(seg_name):
            d = {}
            for r in rows:
                if r["session"] != s or r["seg_type"] != seg_name:
                    continue
                key = (r["round"], r["in_ch"], r["out_ch"], r["frame"])
                d[key] = max(d.get(key, 0), r["window"] + 1)
            return list(d.values())
        summary["counts"][s] = {
            "frames": len({(r["round"], r["in_ch"], r["out_ch"], r["frame"]) for r in rows
                           if r["session"] == s}),
            "windows_S2": sum(1 for r in sub if r["seg_type"] == "S2"),
            "windows_OUT": sum(1 for r in sub if r["seg_type"] == "OUT"),
            "windows_per_frame_S2": median_of(per_frame_counts("S2")),
            "windows_per_frame_OUT": median_of(per_frame_counts("OUT")),
        }

    def route_template(session, in_ch, out_ch, seg):
        vals = [templates[(session, r, in_ch, out_ch, seg)]
                for r in sorted({k[1] for k in templates if k[0] == session})
                if (session, r, in_ch, out_ch, seg) in templates]
        return average_vectors(vals)

    for s in session_names:
        s2 = {(i, j): route_template(s, i, j, "S2") for i in range(1, 9) for j in range(1, 9)}
        out = {(i, j): route_template(s, i, j, "OUT") for i in range(1, 9) for j in range(1, 9)}
        summary["within_session"][s] = {
            "S2_same_identity_median": median_of([
                shifted_cosine(s2[(i, j1)], s2[(i, j2)], MAX_SHIFT)
                for i in range(1, 9) for j1 in range(1, 9) for j2 in range(j1 + 1, 9)]),
            "S2_different_identity_median": median_of([
                shifted_cosine(s2[(i1, j)], s2[(i2, j)], MAX_SHIFT)
                for j in range(1, 9) for i1 in range(1, 9) for i2 in range(i1 + 1, 9)]),
            "OUT_same_identity_median": median_of([
                shifted_cosine(out[(i1, j)], out[(i2, j)], MAX_SHIFT)
                for j in range(1, 9) for i1 in range(1, 9) for i2 in range(i1 + 1, 9)]),
            "OUT_different_identity_median": median_of([
                shifted_cosine(out[(i, j1)], out[(i, j2)], MAX_SHIFT)
                for i in range(1, 9) for j1 in range(1, 9) for j2 in range(j1 + 1, 9)]),
        }

    if len(session_names) >= 2:
        a, b = session_names[0], session_names[1]
        for seg in ("S2", "OUT"):
            vals = [shifted_cosine(route_template(a, i, j, seg), route_template(b, i, j, seg), MAX_SHIFT)
                    for i in range(1, 9) for j in range(1, 9)]
            summary["cross_session"]["%s_same_path" % seg] = {
                "median": median_of(vals), "min": min(vals) if vals else float("nan"),
                "max": max(vals) if vals else float("nan"), "n": len(vals)}

    summary["elapsed_s"] = round(time.time() - started, 1)
    summary["output_dir"] = out_dir
    with open(os.path.join(out_dir, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)

    lines = ["跳线窗口样本  %s" % time.strftime("%Y-%m-%d %H:%M:%S"),
             "输出：%s" % out_dir,
             "窗口：%d 原生点 = %.3f m（参考系 %.3f m），末端剔除 %.0f mm，步进 %d 点"
             % (args.window_points, args.window_points * cal["pitch"],
                args.window_points * cal["pitch"] / cal["a"], args.guard_mm, args.stride_points),
             ""]
    for s in session_names:
        c = summary["counts"][s]
        w = summary["within_session"][s]
        lines.append("[%s] 帧 %d  S2 窗口 %d（每帧中位 %.0f）  OUT 窗口 %d（每帧中位 %.0f）"
                     % (s, c["frames"], c["windows_S2"], c["windows_per_frame_S2"],
                        c["windows_OUT"], c["windows_per_frame_OUT"]))
        lines.append("  S2  同源 %.3f  异源 %.3f" % (w["S2_same_identity_median"],
                                                     w["S2_different_identity_median"]))
        lines.append("  OUT 同源 %.3f  异源 %.3f" % (w["OUT_same_identity_median"],
                                                     w["OUT_different_identity_median"]))
    for k, v in summary["cross_session"].items():
        lines.append("%s 跨会话：中位 %.3f  最小 %.3f  最大 %.3f  n=%d"
                     % (k, v["median"], v["min"], v["max"], v["n"]))
    lines.append("耗时 %.1f s" % summary["elapsed_s"])
    with open(os.path.join(out_dir, "summary.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))

    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump({"created": time.strftime("%Y-%m-%dT%H:%M:%S"),
                   "script": os.path.relpath(os.path.abspath(__file__), ROOT).replace("\\", "/"),
                   "sessions": session_meta, "calibration": summary["calibration"],
                   "parameters": summary["parameters"],
                   "vector_format": "little-endian float32, %d per window, row = one window" % args.window_points,
                   "counts": summary["counts"]}, f, ensure_ascii=False, indent=2)

    labels = []
    for i in range(1, 9):
        labels.append({"jumper_id": "C-%02d" % i, "group": "connection", "key": "in_ch", "value": i})
    for j in range(1, 9):
        labels.append({"jumper_id": "L-%02d" % j, "group": "load", "key": "out_ch", "value": j})
    write_csv(os.path.join(out_dir, "labels.csv"), labels, ["jumper_id", "group", "key", "value"])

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
