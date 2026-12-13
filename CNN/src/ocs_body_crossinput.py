"""跳线本体结构：跨输入通道是否可重复。

grid 每路由 4 帧，分半 2+2 平均后比较：
  同口同输入 / 同口异输入 / 异口
若「同口异输入」显著高于「异口」，说明该段结构只属于跳线，
可作为与 DUT、输入通道都无关的指纹输入，值得上 CNN。
"""

import sys
from itertools import combinations
from pathlib import Path

import numpy as np

sys.path.insert(0, r"c:\Mycode\GM-OFDR\CNN\src")
from lga50_io import parse_raw_frames

STEP = 185.0e-6
GRID = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\grid")
BACK = 0.90


def corr(a, b):
    a = a - a.mean()
    b = b - b.mean()
    d = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / d) if d > 0 else 0.0


def halves(j, i):
    d = GRID / f"out{j}" / f"route_{i:02d}"
    fr = np.concatenate([parse_raw_frames(f) for f in sorted(d.glob("frame_*.bin"))])
    y = fr.mean(axis=0)
    i0, i1 = int(10.7 / STEP), int(12.8 / STEP)
    far = i0 + int(np.argmax(y[i0:i1]))
    a0, a1 = far - int(BACK / STEP), far - int(0.08 / STEP)
    h = fr.shape[0] // 2
    return fr[:h, a0:a1].mean(axis=0), fr[h:, a0:a1].mean(axis=0)


def main() -> int:
    ins = range(1, 9)
    outs = range(1, 9)
    H = {(i, j): halves(j, i) for i in ins for j in outs}

    for label, gj in (("1m 组", range(1, 5)), ("2m 组", range(5, 9))):
        same_in, same_diff_in, diff_port = [], [], []
        for j in gj:
            for i in ins:
                same_in.append(corr(H[(i, j)][0], H[(i, j)][1]))
        for j in gj:
            for i1, i2 in combinations(ins, 2):
                same_diff_in.append(corr(H[(i1, j)][0], H[(i2, j)][0]))
        for j1, j2 in combinations(gj, 2):
            for i in ins:
                diff_port.append(corr(H[(i, j1)][0], H[(i, j2)][0]))
        print(f"\n== {label} ==")
        print(f"同口同输入  中位 {np.median(same_in):+.3f}  p10 {np.percentile(same_in, 10):+.3f}")
        print(f"同口异输入  中位 {np.median(same_diff_in):+.3f}  p10 {np.percentile(same_diff_in, 10):+.3f}")
        print(f"异口        中位 {np.median(diff_port):+.3f}  p90 {np.percentile(diff_port, 90):+.3f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
