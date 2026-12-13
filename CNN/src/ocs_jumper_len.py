"""跳线自身长度：P_far − P_port（远端峰 − 8×8 输出连接器峰）。

思路：绝对位置 = 公共路径(i) + 内部路径(i,j) + 跳线长度(j)。
若 10.05 m 附近那个峰就是 OUT 连接器，则两端相减应消掉公共路径与内部路径，
只剩「连接器到跳线远端」的物理长度 —— 这是跳线自身属性，与 DUT 实例无关。

判据：
  1. 同路由跨会话偏差 < 1 mm；
  2. 跨输入 i 的极差 < 组内最小间距的 1/3；
  3. 组内各口两两间距 > 3 mm。
"""

import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, r"c:\Mycode\GM-OFDR\CNN\src")
from lga50_io import parse_raw_frames

STEP = 185.0e-6
GRID = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\grid")
RUN_IN1 = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\run_in1")


def frames_of(root: Path, j: int, i: int = 1) -> np.ndarray:
    d = root / f"out{j}" / f"route_{i:02d}" if root == GRID else root / f"route_{j:02d}"
    files = sorted(d.glob("frame_*.bin"))
    assert files, str(d)
    return np.concatenate([parse_raw_frames(f) for f in files])


def peak(y: np.ndarray, lo: float, hi: float) -> float:
    i0, i1 = int(lo / STEP), int(hi / STEP)
    k = i0 + int(np.argmax(y[i0:i1]))
    seg = y[k - 2:k + 3]
    m = int(np.argmax(seg))
    off = 0.0
    if 0 < m < seg.size - 1:
        a, b, c = seg[m - 1], seg[m], seg[m + 1]
        den = a - 2 * b + c
        off = 0.5 * (a - c) / den if den != 0 else 0.0
    return (k - 2 + m + off) * STEP * 1000.0


def jumper_len(root: Path, j: int, i: int = 1) -> float:
    y = frames_of(root, j, i).mean(axis=0)
    return peak(y, 10.70, 12.80) - peak(y, 9.70, 10.50)


def main() -> int:
    print("== 跳线长度 L = P_far − P_port（mm） ==")
    print(f"{'OUT':>3} {'run_in1':>10} {'grid':>10} {'偏差':>8}")
    a = {j: jumper_len(RUN_IN1, j) for j in range(1, 9)}
    b = {j: jumper_len(GRID, j) for j in range(1, 9)}
    for j in range(1, 9):
        print(f"{j:>3} {a[j]:10.1f} {b[j]:10.1f} {b[j] - a[j]:8.2f}")

    print()
    print("== 跨输入 i 是否稳定（64 网格） ==")
    print(f"{'OUT':>3} {'均值':>10} {'标准差':>9} {'极差':>8}")
    L = {}
    for j in range(1, 9):
        L[j] = np.array([jumper_len(GRID, j, i) for i in range(1, 9)])
        print(f"{j:>3} {L[j].mean():10.1f} {L[j].std():9.2f} {np.ptp(L[j]):8.2f}")

    print()
    print("== 组内可分性（用 L 的跨 i 均值） ==")
    for name, gj in {"OUT1~4(1m)": [1, 2, 3, 4], "OUT5~8(2m)": [5, 6, 7, 8]}.items():
        v = np.array([L[j].mean() for j in gj])
        gaps = np.diff(np.sort(v))
        print(f"{name:12} 值 {np.round(v, 1)}  最小间距 {gaps.min():.1f} mm"
              f"  跨i极差最大 {max(np.ptp(L[j]) for j in gj):.1f} mm")

    print()
    print("== 单帧可分性：每帧只测 L，按最近口均值判定 ==")
    means = {j: L[j].mean() for j in range(1, 9)}
    allv, per_frame_std = [], {j: [] for j in range(1, 9)}
    hit = total = 0
    for i in range(1, 9):
        for j in range(1, 9):
            y = frames_of(GRID, j, i)
            vals = [peak(f, 10.70, 12.80) - peak(f, 9.70, 10.50) for f in y]
            per_frame_std[j].extend(vals)
            for v in vals:
                guess = min(means, key=lambda k: abs(means[k] - v))
                hit += int(guess == j)
                total += 1
    print(f"单帧 8 类 rank-1 = {hit}/{total} = {hit / total:.3f}")
    print(f"{'OUT':>3} {'单帧标准差 mm':>14}")
    for j in range(1, 9):
        print(f"{j:>3} {np.std(per_frame_std[j]):14.3f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
