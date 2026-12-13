"""8×8 OUT 口指纹初评。

读取 ``--live-capture`` 抓到的逐口原始曲线（每口多帧），评估：
1. 每口的结构性峰位（跨帧稳定性）；
2. 非峰区「体散射」电平相对噪声底的余量；
3. 同口跨帧重复性 vs 异口可分性；
4. 留一帧最近邻 rank-1。

用法：
  python src/ocs8x8_eval.py --dir data/ocs8x8/run1
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from lga50_io import parse_raw_frames

STEP_M = 185.0e-6

# 非峰区窗口（米），用于评估细结构是否可重复
WINDOWS = {
    "5.70~6.60": (5.70, 6.60),
    "7.00~8.30": (7.00, 8.30),
    "9.20~9.90": (9.20, 9.90),
}


def load_routes(root: Path) -> dict[int, np.ndarray]:
    out = {}
    for d in sorted(root.glob("route_*")):
        frames = parse_raw_frames_dir(d)
        if frames is not None:
            out[int(d.name.split("_")[1])] = frames
    return out


def parse_raw_frames_dir(d: Path) -> np.ndarray | None:
    files = sorted(d.glob("frame_*.bin"))
    if not files:
        return None
    return np.concatenate([parse_raw_frames(f) for f in files], axis=0)


def corr(a: np.ndarray, b: np.ndarray) -> float:
    a = a - a.mean()
    b = b - b.mean()
    denom = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / denom) if denom > 0 else 0.0


def find_peaks(y: np.ndarray, floor: float, min_sep_m: float = 0.20) -> list[int]:
    k = 9
    sm = np.convolve(y, np.ones(k) / k, mode="same")
    sep = int(min_sep_m / STEP_M)
    th = floor + 12.0
    idx: list[int] = []
    for i in range(sep, sm.size - sep):
        if sm[i] < th:
            continue
        if sm[i] == sm[i - sep:i + sep + 1].max():
            idx.append(i)
    # 合并相邻（平台会给出多个同高极大）
    merged: list[int] = []
    for i in idx:
        if merged and i - merged[-1] < sep:
            if sm[i] > sm[merged[-1]]:
                merged[-1] = i
            continue
        merged.append(i)
    return merged


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    args = ap.parse_args()

    root = Path(args.dir)
    routes = load_routes(root)
    if not routes:
        print("没有找到 route_* 目录")
        return 1

    n_pt = next(iter(routes.values())).shape[1]
    print(f"数据 {root}  口数={len(routes)}  点数={n_pt}  量程={n_pt * STEP_M:.2f} m")
    print()

    floors = {}
    print("== 1. 结构性峰位（16 帧均值曲线，底噪+12 dB 以上） ==")
    for r, fr in routes.items():
        y = fr.mean(axis=0)
        floor = float(np.median(y[int(y.size * 0.85):]))
        floors[r] = floor
        ps = find_peaks(y, floor)
        parts = []
        for i in ps:
            if i < 20 or i > y.size - 20:
                continue
            pos = []
            for f in fr:
                lo = max(0, i - 60)
                hi = min(f.size, i + 61)
                seg = f[lo:hi]
                j = int(np.argmax(seg))
                # 抛物线插值
                if 0 < j < seg.size - 1:
                    a, b, c = seg[j - 1], seg[j], seg[j + 1]
                    den = a - 2 * b + c
                    off = 0.5 * (a - c) / den if den != 0 else 0.0
                else:
                    off = 0.0
                pos.append((lo + j + off) * STEP_M * 1000.0)
            pos = np.array(pos)
            parts.append(f"{pos.mean():6.1f}mm(±{pos.std():.1f})@{y[i]:5.1f}")
        print(f"OUT{r} floor={floor:6.1f}  " + "  ".join(parts))

    print()
    print("== 2. 非峰区电平余量（相对该口底噪，dB） ==")
    for name, (a, b) in WINDOWS.items():
        i0, i1 = int(a / STEP_M), int(b / STEP_M)
        line = f"{name:12}"
        for r, fr in routes.items():
            m = float(np.median(fr[:, i0:i1]))
            line += f"  OUT{r}:{m - floors[r]:5.1f}"
        print(line)

    print()
    print("== 3. 帧间重复性（同口不同帧，中位相关） vs 口间（异口中位相关） ==")
    for name, (a, b) in WINDOWS.items():
        i0, i1 = int(a / STEP_M), int(b / STEP_M)
        same = []
        for fr in routes.values():
            seg = fr[:, i0:i1]
            for i in range(seg.shape[0]):
                for j in range(i + 1, seg.shape[0]):
                    same.append(corr(seg[i], seg[j]))
        diff = []
        keys = list(routes)
        for x in range(len(keys)):
            for y in range(x + 1, len(keys)):
                A = routes[keys[x]][:, i0:i1].mean(axis=0)
                B = routes[keys[y]][:, i0:i1].mean(axis=0)
                diff.append(corr(A, B))
        print(f"{name:12} 同口 {np.median(same):+.3f} (p10 {np.percentile(same,10):+.3f})"
              f"   异口 {np.median(diff):+.3f} (p90 {np.percentile(diff,90):+.3f})")

    print()
    print("== 4. 留一帧最近邻 rank-1（8 类，模板 = 其余 15 帧均值） ==")
    keys = list(routes)
    for name, (a, b) in WINDOWS.items():
        i0, i1 = int(a / STEP_M), int(b / STEP_M)
        hit = 0
        total = 0
        for k, r in enumerate(keys):
            seg = routes[r][:, i0:i1]
            for i in range(seg.shape[0]):
                tpl = (seg.sum(axis=0) - seg[i]) / (seg.shape[0] - 1)
                scores = []
                for kk, rr in enumerate(keys):
                    other = routes[rr][:, i0:i1]
                    t = tpl if kk == k else other.mean(axis=0)
                    scores.append(corr(seg[i], t))
                if int(np.argmax(scores)) == k:
                    hit += 1
                total += 1
        print(f"{name:12} rank-1 = {hit}/{total} = {hit / total:.3f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
