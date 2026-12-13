"""跳线段是否存在可重复结构：分半平均互相关。

若噪声在帧间独立，16 帧分半（8+8）平均后同一条路由的两半应高度相关；
若相关接近 0，说明该段只有噪声，任何网络（含 CNN）都学不到东西。
同时给出「同口」与「异口」的对照，后者是 CNN 学习的上限。
"""

import sys
from itertools import combinations
from pathlib import Path

import numpy as np

sys.path.insert(0, r"c:\Mycode\GM-OFDR\CNN\src")
from lga50_io import parse_raw_frames

STEP = 185.0e-6
ROOT = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\run_in1")


def corr(a, b):
    a = a - a.mean()
    b = b - b.mean()
    d = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / d) if d > 0 else 0.0


def load(j):
    files = sorted((ROOT / f"route_{j:02d}").glob("frame_*.bin"))
    return np.concatenate([parse_raw_frames(f) for f in files])


def main() -> int:
    data = {j: load(j) for j in range(1, 9)}
    print(f"每口帧数 {next(iter(data.values())).shape[0]}  点数 {next(iter(data.values())).shape[1]}")

    for back, label, outs in ((0.90, "1m 组", range(1, 5)), (1.72, "2m 组", range(5, 9))):
        print(f"\n== {label}：离远端 0.08~{0.08 + back:.2f} m ==")
        halves = {}
        for j in outs:
            fr = data[j]
            n = fr.shape[0]
            far = int(12.8 / STEP)
            i0, i1 = int(10.7 / STEP), int(12.8 / STEP)
            far = i0 + int(np.argmax(fr.mean(axis=0)[i0:i1]))
            a0 = far - int(back / STEP)
            a1 = far - int(0.08 / STEP)
            h = n // 2
            halves[j] = (fr[:h, a0:a1].mean(axis=0), fr[h:, a0:a1].mean(axis=0))

        same = [corr(halves[j][0], halves[j][1]) for j in outs]
        diff = [corr(halves[a][0], halves[b][0]) for a, b in combinations(outs, 2)]
        print(f"分半平均 同口相关 中位 {np.median(same):+.3f}  {np.round(same, 3)}")
        print(f"分半平均 异口相关 中位 {np.median(diff):+.3f}  p90 {np.percentile(diff, 90):+.3f}")

        # 单帧层面的同类对比
        one_same, one_diff = [], []
        for j in outs:
            fr = data[j]
            for x in range(fr.shape[0]):
                for y in range(x + 1, fr.shape[0]):
                    one_same.append(corr(seg_of(fr[x]), seg_of(fr[y])))
        print(f"单帧 同口相关 中位 {np.median(one_same):+.3f}")


def seg_of(row):
    far = int(11.2 / STEP)
    return row[far - int(0.9 / STEP):far - int(0.08 / STEP)]


if __name__ == "__main__":
    raise SystemExit(main())
