#!/usr/bin/env python3
"""GM-IX 底噪抖动统计：64 路 × 8 帧，每帧 4 个平缓段。

数据：devices/yinxun2/capture/jumpers_C01_08_C11U_C18U_1r_20261204_143108
口径：
- 第一峰（约 1.089 m）及之前是设备内光路，统计从 1.2 m 开始；
- 将 1.2~68.133 m 分成 4 个等长距离分区；
- 每帧在每个分区内取 1 个 2048 点（0.8718 m）的段，选峰峰值最小的段（最有利估计）；
- 抖动幅度 = 段内 max - min；同时记录段内 σ。
"""
from __future__ import annotations

import csv
import json
import math
import statistics
from pathlib import Path

import numpy as np

ROOT = Path(r"c:\Mycode\GM-OFDR\devices\yinxun2\capture\jumpers_C01_08_C11U_C18U_1r_20261204_143108")
OUT = Path(r"c:\Mycode\GM-OFDR\Study\GM-IX_底噪抖动_2026-12-07")
DATA = OUT / "data"
SEG_POINTS = 2048
START_M = 1.20


def load_meta():
    meta = json.loads((ROOT / "meta.json").read_text(encoding="utf-8"))
    return float(meta["step_m"]), int(meta["points"])


def frame_files():
    for path_dir in sorted(p for p in ROOT.iterdir() if p.is_dir()):
        for f in sorted(path_dir.glob("frame_*.bin")):
            yield path_dir.name, f


def main() -> int:
    pitch, points = load_meta()
    end_m = (points - 1) * pitch
    edges = [START_M + (end_m - START_M) * k / 4.0 for k in range(5)]
    DATA.mkdir(parents=True, exist_ok=True)

    rows = []
    for path, f in frame_files():
        levels = np.fromfile(f, dtype="<f8")
        for z in range(4):
            i0 = int(math.ceil(edges[z] / pitch))
            i1 = int(math.floor(edges[z + 1] / pitch))
            best = None
            i = i0
            while i + SEG_POINTS - 1 <= i1:
                seg = levels[i:i + SEG_POINTS]
                p2p = float(seg.max() - seg.min())
                std = float(seg.std())
                if best is None or p2p < best[0] or (p2p == best[0] and std < best[1]):
                    best = (p2p, std, float(seg.mean()), i)
                i += SEG_POINTS
            if best is None:
                continue
            p2p, std, mean, idx = best
            rows.append({
                "path": path,
                "frame": f.stem,
                "zone": z + 1,
                "start_m": idx * pitch,
                "end_m": (idx + SEG_POINTS - 1) * pitch,
                "mean_db": mean,
                "p2p_db": p2p,
                "std_db": std,
            })

    cols = list(rows[0].keys())
    csv_path = DATA / "noise_jitter_segments.csv"
    with open(csv_path, "w", encoding="utf-8", newline="") as fh:
        fh.write("# dataset=jumpers_C01_08_C11U_C18U_1r_20261204_143108 m=1 n=4 "
                 "seg_points=%d start_m=%.2f\n" % (SEG_POINTS, START_M))
        fh.write(",".join(cols) + "\n")
        for r in rows:
            fh.write(",".join(("%.6f" % r[c]) if isinstance(r[c], float) else str(r[c])
                              for c in cols) + "\n")

    def q(vals, p):
        s = sorted(vals)
        return s[min(len(s) - 1, int(round(p * (len(s) - 1))))]

    print("segments", len(rows), "paths", len(set(r["path"] for r in rows)))
    for z in range(1, 5):
        sel = [r for r in rows if r["zone"] == z]
        p = [r["p2p_db"] for r in sel]
        sd = [r["std_db"] for r in sel]
        st = [r["start_m"] for r in sel]
        print("zone%d n=%d dist %.2f~%.2f m | p2p mean %.2f median %.2f p95 %.2f | std mean %.2f" %
              (z, len(sel), q(st, 0.05), q(st, 0.95),
               sum(p) / len(p), statistics.median(p), q(p, 0.95), sum(sd) / len(sd)))

    all_p = [r["p2p_db"] for r in rows]
    per_frame = {}
    for r in rows:
        per_frame.setdefault((r["path"], r["frame"]), []).append(r["p2p_db"])
    frame_max = [max(v) for v in per_frame.values()]
    frame_mean = [sum(v) / len(v) for v in per_frame.values()]
    per_path = {}
    for r in rows:
        per_path.setdefault(r["path"], []).append(r["p2p_db"])
    path_mean = [sum(v) / len(v) for v in per_path.values()]

    print("\n全部 %d 段：p2p mean %.2f  median %.2f  p95 %.2f  max %.2f | std mean %.2f" %
          (len(all_p), sum(all_p) / len(all_p), statistics.median(all_p),
           q(all_p, 0.95), max(all_p), sum(r["std_db"] for r in rows) / len(rows)))
    print("每帧 4 段平均 p2p：mean %.2f median %.2f p95 %.2f" %
          (sum(frame_mean) / len(frame_mean), statistics.median(frame_mean), q(frame_mean, 0.95)))
    print("每帧 4 段最大 p2p：mean %.2f median %.2f p95 %.2f" %
          (sum(frame_max) / len(frame_max), statistics.median(frame_max), q(frame_max, 0.95)))
    print("64 路各自平均 p2p：min %.2f median %.2f max %.2f" %
          (min(path_mean), statistics.median(path_mean), max(path_mean)))
    for th in (15.0, 18.0, 20.0):
        n = sum(1 for v in all_p if v >= th)
        print("p2p >= %.0f dB：%d/%d (%.1f%%)" % (th, n, len(all_p), 100.0 * n / len(all_p)))

    print("CSV:", csv_path)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
