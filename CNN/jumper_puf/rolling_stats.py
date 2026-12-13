# -*- coding: utf-8 -*-
"""滚动 4 段数据的两项核查：

1) 同帧 4 个滚动窗之间的冗余（相邻/首尾余弦中位），用于估计有效独立观测数；
2) 窗口内是否含接口/端面反射（窗内最大值相对窗中位的抬升，dB），
   排除强峰后即可认为窗口只含线内瑞利散射。
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import statistics

import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "CNN", "runs", "jumper_puf")


def load_windows(root, npts):
    by_file = {}
    with open(os.path.join(root, "segments.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["valid"] != "1":
                continue
            by_file.setdefault(r["vector_file"], []).append(r)
    groups = {}
    for rel, items in by_file.items():
        arr = np.fromfile(os.path.join(root, rel), dtype="<f4").reshape(-1, npts)
        for r in items:
            key = (int(r["round"]), int(r["in_ch"]), int(r["out_ch"]), r["seg_type"], int(r["frame"]))
            groups.setdefault(key, []).append((int(r["window"]), arr[int(r["vector_index"])],
                                               float(r["win_start_native_m"])))
    for k in groups:
        groups[k].sort(key=lambda t: t[0])
    return groups


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--windows", default=os.path.join(
        ROOT, "devices", "yinxun2", "capture", "jumper_windows_C01_08_L01_08_roll4_20261201"))
    ap.add_argument("--capture", default=os.path.join(
        ROOT, "devices", "yinxun2", "capture", "jumpers_C01_08_L01_08_4r_20261201_140238"))
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--peak-sample-per-round", type=int, default=64)
    args = ap.parse_args()

    groups = load_windows(args.windows, args.points)
    counts = {}
    for v in groups.values():
        counts[len(v)] = counts.get(len(v), 0) + 1
    print("帧-段组数 %d，窗数分布 %s" % (len(groups), counts))

    adj, far = [], []
    for items in groups.values():
        if len(items) < 4:
            continue
        vec = np.stack([t[1] for t in items]).astype(np.float64)
        vec -= vec.mean(1, keepdims=True)
        vec /= np.linalg.norm(vec, axis=1, keepdims=True) + 1e-12
        for i in range(3):
            adj.append(float(vec[i] @ vec[i + 1]))
        far.append(float(vec[0] @ vec[3]))
    print("同帧滚动窗余弦：相邻中位 %.3f  首尾中位 %.3f"
          % (statistics.median(adj), statistics.median(far)))

    # 窗内强峰检查：按 轮 × 路由 抽帧
    pitch = 0.000425836343
    sampled = 0
    lifts = []
    worst = None
    for (rnd, i, j, seg, frame), items in groups.items():
        if frame != 0:
            continue
        if sampled >= args.peak_sample_per_round * 4:
            continue
        sampled += 1
        path = os.path.join(args.capture, "r%d" % rnd,
                            "in%02d_out%02d" % (i, j), "frame_000.bin")
        if not os.path.isfile(path):
            continue
        levels = np.fromfile(path, dtype="<f8")
        for win, _, start_m in items:
            a = int(round(start_m / pitch))
            body = levels[a:a + args.points]
            if len(body) < args.points:
                continue
            lift = float(body.max() - np.median(body))
            lifts.append(lift)
            if worst is None or lift > worst[0]:
                worst = (lift, rnd, i, j, seg, win)

    lifts.sort()
    print("窗内抬升 dB：中位 %.1f  p99 %.1f  最大 %.1f（%s）"
          % (statistics.median(lifts), lifts[int(len(lifts) * 0.99) - 1], lifts[-1], worst))

    result = {"frames_groups": len(groups), "windows_per_frame": counts,
              "rolling_adjacent_cos_median": statistics.median(adj),
              "rolling_first_last_cos_median": statistics.median(far),
              "windows_checked": len(lifts),
              "lift_db": {"median": statistics.median(lifts),
                          "p99": lifts[int(len(lifts) * 0.99) - 1], "max": lifts[-1],
                          "max_case": worst}}
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, "rolling_stats.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("写出", path)


if __name__ == "__main__":
    main()
