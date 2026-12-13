# -*- coding: utf-8 -*-
"""FLA-T(LGA50) 末段 8 根 2 m 跳线的带标签窗口数据集（10.12 m 口径）。

拓扑：OFDR → 1 m 跳线 → 1×8 OCS → 2 m 跳线 → 8×8 OCS → 2 m 跳线 ×8（目标，接 OUT1~8）
峰位：P3≈3.435 m（8×8 入侧连接面）、P4≈5.528 m、P7≈10.05 m、P8≈12.12 m。
身份口径：out_ch（8 类）；in_ch 只作通道变量，不参与标签。

切窗口径与 `extract_lga50_windows.py` 完全一致：
  锚点 P8、近端 P7、末端剔 5 mm、2048 点（0.37888 m）、自锚点往回切、近端剔 5 mm；
  向量 = 4 点居中滑动均值去趋势 → 零均值 → 单位方差（float32）。
窗口实际覆盖约 10.19~12.09 m，即"10.12 m 口径"区间。

用法：
    python extract_f480_windows.py --src devices/lga50/capture/f480_targets_4r_20261120 \
        --out devices/lga50/capture/f480_windows_4r_20261120
输出：segments.csv / vectors/ / summary.json / summary.txt / labels.csv
"""

from __future__ import annotations

import argparse
import csv
import itertools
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
SESSION = "FLA_T_f480_4r_20261120"
ANCHOR_WINDOWS_M = {"P7": (9.70, 10.50), "P8": (10.70, 12.70)}
SPAN_M = (0.9, 2.3)
IDS = list(range(1, 9))
ROUNDS = (1, 2, 3, 4)

FIELDS = ["session", "round", "in_ch", "out_ch", "frame", "seg_type", "window",
          "valid", "error", "anchor", "near", "anchor_pos_native_m", "near_pos_native_m",
          "span_native_m", "win_start_native_m", "win_end_native_m",
          "offset_from_anchor_m", "seg_median_db", "prominence_db",
          "vector_file", "vector_index", "window_points", "window_length_m"]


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
    return x - np.convolve(xp, np.ones(w) / w, mode="valid")[:len(x)]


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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=os.path.join(PROJECT, "devices", "lga50", "capture",
                                                  "f480_targets_4r_20261120"))
    ap.add_argument("--out", default=os.path.join(PROJECT, "devices", "lga50", "capture",
                                                  "f480_windows_4r_20261120"))
    args = ap.parse_args()
    src, out = os.path.abspath(args.src), os.path.abspath(args.out)
    if os.path.isdir(out) and os.listdir(out):
        sys.stderr.write("输出目录非空：" + out + "\n")
        return 2
    os.makedirs(out, exist_ok=True)

    rows, stats = [], {"frames": 0, "windows": 0, "invalid": 0}
    frame_keys = set()
    by_file = {}
    t0 = time.time()
    for rnd in ROUNDS:
        vec_dir = os.path.join(out, "vectors", SESSION, "r%04d" % rnd)
        os.makedirs(vec_dir, exist_ok=True)
        for in_ch, out_ch in itertools.product(IDS, IDS):
            route_dir = os.path.join(src, "r%d" % rnd, "in%02d_out%02d" % (in_ch, out_ch))
            files = sorted(f for f in os.listdir(route_dir) if f.startswith("frame_"))
            blobs, index = [], 0
            rel_vec = os.path.join("vectors", SESSION, "r%04d" % rnd,
                                   "in%02d_out%02d_OUT.f32" % (in_ch, out_ch))
            for fn in files:
                frame_no = int(fn[6:-4])
                frame_keys.add((in_ch, out_ch, frame_no))
                levels = parse_raw_frames(os.path.join(route_dir, fn))[0]
                stats["frames"] += 1
                anchor_pos, _ = max_in(levels, *ANCHOR_WINDOWS_M["P8"])
                near_pos, _ = max_in(levels, *ANCHOR_WINDOWS_M["P7"])
                base = {"session": SESSION, "round": rnd, "in_ch": in_ch, "out_ch": out_ch,
                        "frame": frame_no, "seg_type": "OUT", "anchor": "P8", "near": "P7",
                        "window_points": NPTS, "window_length_m": "%.6f" % (NPTS * PITCH_M),
                        "anchor_pos_native_m": "", "near_pos_native_m": "",
                        "span_native_m": "", "win_start_native_m": "", "win_end_native_m": "",
                        "offset_from_anchor_m": "", "seg_median_db": "",
                        "prominence_db": "", "vector_file": "", "vector_index": -1}
                if anchor_pos is None or near_pos is None:
                    rows.append(dict(base, window=-1, valid=0, error="锚点/近端窗口内无峰"))
                    stats["invalid"] += 1
                    continue
                span = anchor_pos - near_pos
                base.update({"anchor_pos_native_m": "%.6f" % anchor_pos,
                             "near_pos_native_m": "%.6f" % near_pos,
                             "span_native_m": "%.6f" % span})
                if not (SPAN_M[0] <= span <= SPAN_M[1]):
                    rows.append(dict(base, window=-1, valid=0,
                                     error="跨距 %.3f m 超出 [%.1f, %.1f]" % (span, *SPAN_M)))
                    stats["invalid"] += 1
                    continue
                end_m, w = anchor_pos - GUARD_M, 0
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
                        body = levels[idx:idx + NPTS]
                        seg = detrend_ma(body)
                        rows.append(dict(base, window=w, valid=1, error="",
                                         win_start_native_m="%.6f" % start_m,
                                         win_end_native_m="%.6f" % end_m,
                                         offset_from_anchor_m="%.6f" % (end_m - anchor_pos),
                                         seg_median_db="%.2f" % float(np.median(seg)),
                                         prominence_db="%.2f" % (float(np.max(seg)) -
                                                                 float(np.median(seg))),
                                         vector_file=rel_vec, vector_index=index))
                        blobs.append(vec)
                        index += 1
                        stats["windows"] += 1
                    end_m = start_m
                    w += 1
            if blobs:
                np.concatenate(blobs).tofile(os.path.join(out, rel_vec))
                by_file[rel_vec] = len(blobs)

    with open(os.path.join(out, "segments.csv"), "w", newline="", encoding="utf-8") as f:
        wr = csv.DictWriter(f, fieldnames=FIELDS)
        wr.writeheader()
        for r in rows:
            wr.writerow(r)

    with open(os.path.join(out, "labels.csv"), "w", newline="", encoding="utf-8") as f:
        wr = csv.writer(f)
        wr.writerow(["out_ch", "label"])
        for i in IDS:
            wr.writerow([i, "C-%02d-U" % i])

    arr = {}
    for rel in by_file:
        arr[rel] = np.fromfile(os.path.join(out, rel), dtype="<f4").reshape(-1, NPTS)
    vecs = {}
    for r in rows:
        if r["valid"] == 1:
            vecs[id(r)] = arr[r["vector_file"]][r["vector_index"]]
    by_ident = {}
    for r in rows:
        if r["valid"] == 1:
            by_ident.setdefault(r["out_ch"], []).append(r)
    same, diff = [], []
    for ident, items in by_ident.items():
        picked, seen = [], set()
        for r in items:
            if r["vector_file"] not in seen and len(picked) < 8:
                seen.add(r["vector_file"])
                picked.append(r)
        for a, b in itertools.combinations(picked, 2):
            same.append(float(unit(vecs[id(a)]) @ unit(vecs[id(b)])))
    ids = sorted(by_ident)
    for x, y in itertools.combinations(ids, 2):
        diff.append(float(unit(vecs[id(by_ident[x][0])]) @ unit(vecs[id(by_ident[y][0])])))

    summary = {"session": SESSION, "src": src, "output": out, "pitch_m": PITCH_M,
               "window_points": NPTS, "window_length_m": NPTS * PITCH_M,
               "anchor": "P8", "near": "P7", "guard_m": GUARD_M,
               "identity": "out_ch", "rounds": list(ROUNDS),
               "stats": {"frames": stats["frames"], "windows": stats["windows"],
                         "invalid": stats["invalid"],
                         "elapsed_s": round(time.time() - t0, 1)},
               "similarity": {"same_identity_median": float(np.median(same)),
                              "different_identity_median": float(np.median(diff)),
                              "n_same": len(same), "n_diff": len(diff)}}
    with open(os.path.join(out, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2)
    lines = ["FLA-T(LGA50) 末段跳线窗口  %s" % time.strftime("%Y-%m-%d %H:%M:%S"),
             "输入：%s" % src, "输出：%s" % out,
             "窗口：%d 点 × %.6f m/点 = %.6f m（自 P8 往回切，末/近端各剔 5 mm）"
             % (NPTS, PITCH_M, NPTS * PITCH_M),
             "帧 %d，窗口 %d，无效 %d，耗时 %.1f s"
             % (stats["frames"], stats["windows"], stats["invalid"], summary["stats"]["elapsed_s"]),
             "同身份单帧余弦中位 %.3f，异身份 %.3f（n=%d/%d）"
             % (summary["similarity"]["same_identity_median"],
                summary["similarity"]["different_identity_median"], len(same), len(diff))]
    with open(os.path.join(out, "summary.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
