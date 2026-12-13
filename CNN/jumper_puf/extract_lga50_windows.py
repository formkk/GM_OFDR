# -*- coding: utf-8 -*-
"""从浩恒 LGA50 抓包抽 2048 点逻辑窗口，供无标签域预训练使用。

口径与映讯 `yx2_jumper_windows.py` 对齐（远端剔 5 mm、往前取 2048 原生点、步进 2048、
4 点居中滑动均值去趋势、零均值单位方差），但轴按 LGA50 自身栅格 185 µm：
一个窗口 = 2048 × 185 µm = 0.37888 m，**不可与映讯的 0.8721128 m 混用同一字段**。

段定义（LGA50 参考系实测峰位 P3 3.44 / P4 5.53 / P7 10.10 / P8 11.14~12.37 m）：
  S2 ：P4 锚点 → 往 P3 方向切；身份 = in_ch（1×8 输入侧那根 2 m 跳线）
  OUT：P8 锚点 → 往 P7 方向切；身份 = out_ch（输出侧跳线）

用法：
    python CNN/jumper_puf/extract_lga50_windows.py
    python CNN/jumper_puf/extract_lga50_windows.py --src <capture_dir> --out <dir>
输出：<out>/segments.csv、vectors/<session>/r0001/*.f32、summary.json、summary.txt
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import sys
import time

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, os.path.join(PROJECT, "CNN", "src"))

from lga50_io import parse_raw_frames  # noqa: E402

PITCH_M = 185.0e-6
NPTS = 2048
MA_WINDOW = 4
GUARD_M = 0.005
NEAR_GUARD_M = 0.005
SESSION = "LGA50_20261113_142707"
DEFAULT_SRC = os.path.join(PROJECT, "CNN", "data", "rawdata", "capture_20261113_142707")
DEFAULT_OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf", "lga50_windows_20261113")

ANCHOR_WINDOWS_M = {
    "P3": (3.25, 3.60),
    "P4": (5.35, 5.70),
    "P7": (9.70, 10.50),
    "P8": (10.70, 12.70),
}

SEGMENTS = {
    "S2": {"anchor": "P4", "near": "P3", "span_m": (1.9, 2.3), "ident": "in_ch"},
    "OUT": {"anchor": "P8", "near": "P7", "span_m": (0.9, 2.3), "ident": "out_ch"},
}


def max_in(levels, lo_m, hi_m):
    lo = max(0, int(lo_m / PITCH_M))
    hi = min(len(levels), int(hi_m / PITCH_M))
    if hi - lo < 3:
        return None, None
    k = lo + int(np.argmax(levels[lo:hi]))
    return k * PITCH_M, float(levels[k])


def detrend_ma(x, w=MA_WINDOW):
    pad = w // 2
    xp = np.pad(x, pad, mode="edge")
    kernel = np.ones(w, dtype=np.float64) / w
    return x - np.convolve(xp, kernel, mode="valid")[: len(x)]


def window_vector(levels, start_idx):
    raw = np.asarray(levels[start_idx:start_idx + NPTS], dtype=np.float64)
    if raw.size != NPTS:
        return None
    v = detrend_ma(raw)
    v = v - v.mean()
    sd = float(np.linalg.norm(v) / np.sqrt(len(v)))
    if not (sd > 1e-9):
        return None
    return (v / (sd * np.sqrt(len(v)))).astype(np.float32)


def unit(v):
    v = np.asarray(v, dtype=np.float64)
    v = v - v.mean()
    n = np.linalg.norm(v)
    return v / n if n > 0 else v


def cosine(a, b):
    return float(unit(a) @ unit(b))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=DEFAULT_SRC)
    ap.add_argument("--out", default=DEFAULT_OUT)
    args = ap.parse_args()
    src, out = os.path.abspath(args.src), os.path.abspath(args.out)
    if os.path.isdir(out) and os.listdir(out):
        sys.stderr.write("输出目录非空：" + out + "\n")
        return 2
    os.makedirs(out, exist_ok=True)

    routes = {}
    with open(os.path.join(src, "manifest.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            routes.setdefault((int(r["in"]), int(r["out"])), []).append(r["file"])

    rows, stats = [], {"frames": 0, "parsed": 0, "windows": {"S2": 0, "OUT": 0},
                       "invalid": 0}
    frame_keys = set()
    t0 = time.time()
    for n, (in_ch, out_ch) in enumerate(sorted(routes), 1):
        vec_dir = os.path.join(out, "vectors", SESSION, "r0001")
        os.makedirs(vec_dir, exist_ok=True)
        for seg_name, spec in SEGMENTS.items():
            blobs, index = [], 0
            for rel in sorted(routes[(in_ch, out_ch)]):
                frame_no = int(os.path.basename(rel)[6:-4])
                frame_keys.add((in_ch, out_ch, frame_no))
                levels = parse_raw_frames(os.path.join(src, rel))[0]
                stats["parsed"] += 1
                anchor_pos, anchor_db = max_in(levels, *ANCHOR_WINDOWS_M[spec["anchor"]])
                near_pos, _ = max_in(levels, *ANCHOR_WINDOWS_M[spec["near"]])
                base = {"session": SESSION, "round": 1, "in_ch": in_ch, "out_ch": out_ch,
                        "frame": frame_no, "seg_type": seg_name,
                        "anchor": spec["anchor"], "near": spec["near"],
                        "window_points": NPTS, "window_length_m": "%.6f" % (NPTS * PITCH_M),
                        "anchor_pos_native_m": "", "near_pos_native_m": "", "span_native_m": "",
                        "win_start_native_m": "", "win_end_native_m": "",
                        "offset_from_anchor_m": "", "seg_median_db": "", "prominence_db": "",
                        "vector_file": "", "vector_index": -1}
                if anchor_pos is None or near_pos is None:
                    rows.append(dict(base, window=-1, valid=0, error="锚点/近端窗口内无峰"))
                    stats["invalid"] += 1
                    continue
                span = anchor_pos - near_pos
                base.update({"anchor_pos_native_m": "%.6f" % anchor_pos,
                             "near_pos_native_m": "%.6f" % near_pos,
                             "span_native_m": "%.6f" % span})
                lo, hi = spec["span_m"]
                if not (lo <= span <= hi):
                    rows.append(dict(base, window=-1, valid=0,
                                     error="跨距 %.3f m 超出 [%.1f, %.1f]" % (span, lo, hi)))
                    stats["invalid"] += 1
                    continue
                end_m = anchor_pos - GUARD_M
                w = 0
                while True:
                    start_m = end_m - NPTS * PITCH_M
                    if start_m <= near_pos + NEAR_GUARD_M or start_m < 0:
                        break
                    idx = int(round(start_m / PITCH_M))
                    vec = window_vector(levels, idx)
                    if vec is None:
                        rows.append(dict(base, window=w, valid=0, error="窗口提取失败",
                                         win_start_native_m="%.6f" % start_m,
                                         win_end_native_m="%.6f" % end_m))
                        stats["invalid"] += 1
                    else:
                        body = levels[idx:idx + NPTS].astype(np.float64)
                        rows.append(dict(base, window=w, valid=1, error="",
                                         win_start_native_m="%.6f" % start_m,
                                         win_end_native_m="%.6f" % end_m,
                                         offset_from_anchor_m="%.6f" % (anchor_pos - end_m),
                                         seg_median_db="%.2f" % float(np.median(body)),
                                         prominence_db="%.2f" % (anchor_db - float(np.median(body))),
                                         vector_index=index))
                        blobs.append(vec.tobytes())
                        index += 1
                    w += 1
                    end_m -= NPTS * PITCH_M
            stats["windows"][seg_name] += index
            path = os.path.join(out, "vectors", SESSION, "r0001",
                                "in%02d_out%02d_%s.f32" % (in_ch, out_ch, seg_name))
            with open(path, "wb") as f:
                f.write(b"".join(blobs))
            rel_path = os.path.relpath(path, out).replace("\\", "/")
            for row in rows:
                if (row["in_ch"] == in_ch and row["out_ch"] == out_ch
                        and row["seg_type"] == seg_name and row["valid"] == 1):
                    row["vector_file"] = rel_path
        if n % 8 == 0:
            print("  路由 %d/%d  %.0fs" % (n, len(routes), time.time() - t0))

    fields = ["session", "round", "in_ch", "out_ch", "frame", "seg_type", "window", "valid",
              "error", "anchor", "near", "anchor_pos_native_m", "near_pos_native_m",
              "span_native_m", "win_start_native_m", "win_end_native_m",
              "offset_from_anchor_m", "seg_median_db", "prominence_db",
              "vector_file", "vector_index", "window_points", "window_length_m"]
    with open(os.path.join(out, "segments.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader()
        for row in rows:
            w.writerow(row)

    # 描述性自检：同身份（跨路由）/ 异身份的单帧余弦
    stats["frames"] = len(frame_keys)
    by_file = {}
    for row in rows:
        if row["valid"] == 1:
            by_file.setdefault(row["vector_file"], []).append(row)
    vecs = {}
    for rel, items in by_file.items():
        arr = np.fromfile(os.path.join(out, rel), dtype="<f4").reshape(-1, NPTS)
        for row in items:
            vecs[id(row)] = arr[row["vector_index"]].astype(np.float64)
    summary = {"session": SESSION, "src": src, "output": out,
               "pitch_m": PITCH_M, "window_points": NPTS,
               "window_length_m": NPTS * PITCH_M,
               "segments": SEGMENTS, "anchor_windows_m": ANCHOR_WINDOWS_M,
               "stats": stats, "similarity": {}}
    for seg_name, spec in SEGMENTS.items():
        sub = [r for r in rows if r["valid"] == 1 and r["seg_type"] == seg_name]
        same, diff = [], []
        by_ident = {}
        for r in sub:
            by_ident.setdefault(r[spec["ident"]], []).append(r)
        for ident, items in by_ident.items():
            picked, seen_files = [], set()
            for r in items:
                if r["vector_file"] not in seen_files and len(picked) < 8:
                    seen_files.add(r["vector_file"])
                    picked.append(r)
            for i in range(len(picked)):
                for j in range(i + 1, len(picked)):
                    same.append(cosine(vecs[id(picked[i])], vecs[id(picked[j])]))
        ids = sorted(by_ident)
        for x in range(len(ids)):
            for y in range(x + 1, len(ids)):
                a, b = by_ident[ids[x]][0], by_ident[ids[y]][0]
                diff.append(cosine(vecs[id(a)], vecs[id(b)]))
        summary["similarity"][seg_name] = {
            "identities": len(ids),
            "same_identity_median": float(np.median(same)) if same else None,
            "different_identity_median": float(np.median(diff)) if diff else None,
            "n_same": len(same), "n_diff": len(diff)}
    summary["elapsed_s"] = round(time.time() - t0, 1)
    with open(os.path.join(out, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)
    lines = ["浩恒 LGA50 逻辑窗口  %s" % time.strftime("%Y-%m-%d %H:%M:%S"),
             "输入：%s" % src, "输出：%s" % out,
             "窗口：%d 点 × %.6f m/点 = %.6f m（与映讯 0.8721 m 不同口径）"
             % (NPTS, PITCH_M, NPTS * PITCH_M),
             "帧 %d，S2 窗口 %d，OUT 窗口 %d，无效 %d，耗时 %.1f s"
             % (stats["frames"], stats["windows"]["S2"], stats["windows"]["OUT"],
                stats["invalid"], summary["elapsed_s"])]
    for seg_name, v in summary["similarity"].items():
        lines.append("%s：身份 %d，同身份单帧余弦中位 %.3f，异身份 %.3f"
                     % (seg_name, v["identities"],
                        v["same_identity_median"] or float("nan"),
                        v["different_identity_median"] or float("nan")))
    with open(os.path.join(out, "summary.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
