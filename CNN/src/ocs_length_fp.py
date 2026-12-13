"""候选特征验证：跳线远端峰位置（= 跳线实际制造长度）是否可作为 OUT 口身份。

关键前提：远端峰绝对位置 = f(输入通道 i, 输出口 j)。要消除 i 的影响，
必须固定同一输入。已有数据里 run_in1（固定 IN1 扫 8 口）与 grid/out<j>/route_01
（IN1→OUTj）是完全相同的路由，跨两次独立会话，可用来验证位置稳定性。

若偏差 < 1 mm 且组内最小间距 > 3 mm，则「差分长度指纹」方案成立：
  注册与验证都固定 IN1 → 逐口测远端峰位置 → 比对差分模式。
"""

import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, r"c:\Mycode\GM-OFDR\CNN\src")
from lga50_io import parse_raw_frames

STEP = 185.0e-6


def far_pos(frames: np.ndarray) -> float:
    y = frames.mean(axis=0)
    i0, i1 = int(10.7 / STEP), int(12.8 / STEP)
    idx = i0 + int(np.argmax(y[i0:i1]))
    seg = y[idx - 2:idx + 3]
    k = int(np.argmax(seg))
    if 0 < k < seg.size - 1:
        a, b, c = seg[k - 1], seg[k], seg[k + 1]
        den = a - 2 * b + c
        off = 0.5 * (a - c) / den if den != 0 else 0.0
    else:
        off = 0.0
    return (idx - 2 + k + off) * STEP * 1000.0


def route_frames(root: Path, out_j: int) -> np.ndarray:
    files = sorted((root / f"route_{out_j:02d}").glob("frame_*.bin"))
    assert files, f"{root}/route_{out_j:02d} 无文件"
    return np.concatenate([parse_raw_frames(f) for f in files])


def main() -> int:
    run_in1 = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\run_in1")
    grid = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\grid")

    print("== 远端峰位置：同路由（IN1→OUTj）跨两次独立会话 ==")
    print(f"{'OUT':>3} {'run_in1(mm)':>11} {'grid(mm)':>10} {'偏差(mm)':>9}")
    p_run, p_grid = {}, {}
    for j in range(1, 9):
        a = route_frames(run_in1, j)
        b = route_frames(grid / f"out{j}", 1)
        pa, pb = far_pos(a), far_pos(b)
        p_run[j], p_grid[j] = pa, pb
        print(f"{j:>3} {pa:11.1f} {pb:10.1f} {pb - pa:9.2f}")

    print()
    print("== 差分长度模式（相对 OUT1，抵消公共路径平移） ==")
    print(f"{'OUT':>3} {'run_in1 差分':>12} {'grid 差分':>10} {'偏差(mm)':>9}")
    for j in range(1, 9):
        dr, dg = p_run[j] - p_run[1], p_grid[j] - p_grid[1]
        print(f"{j:>3} {dr:12.1f} {dg:10.1f} {dg - dr:9.2f}")

    print()
    print("== 组内最小间距（run_in1 差分，可分性下限） ==")
    groups = {"OUT1~4(1m)": [1, 2, 3, 4], "OUT5~8(2m)": [5, 6, 7, 8]}
    for name, gj in groups.items():
        v = sorted(p_run[j] - p_run[1] for j in gj)
        gaps = [round(b - a, 1) for a, b in zip(v[:-1], v[1:])]
        print(f"{name:12} 位置(相对OUT1): {v}  最小间距: {min(gaps) if len(gaps) else '-'} mm")

    print()
    print("== 跨会话稳定性 vs 组内间距 的裕量 ==")
    dev = max(abs(p_grid[j] - p_run[j]) for j in range(1, 9))
    print(f"跨会话最大绝对偏差 {dev:.2f} mm（应 << 组内最小间距）")

    print()
    print("== 差分模式是否与输入通道无关（64 网格） ==")
    pos = {}
    for i in range(1, 9):
        for j in range(1, 9):
            pos[(i, j)] = far_pos(route_frames(grid / f"out{j}", i))

    print("D(i,j) = P(IN_i→OUT_j) − P(IN_i→OUT_1)，单位 mm")
    header = "i\\j " + "".join(f"{j:>9}" for j in range(1, 9))
    print(header)
    for i in range(1, 9):
        row = f"{i:>3} " + "".join(f"{pos[(i, j)] - pos[(i, 1)]:9.1f}" for j in range(1, 9))
        print(row)

    print()
    print(f"{'OUT':>3} {'D 均值':>10} {'D 跨i标准差':>12} {'D 跨i极差':>10}")
    for j in range(1, 9):
        v = np.array([pos[(i, j)] - pos[(i, 1)] for i in range(1, 9)])
        print(f"{j:>3} {v.mean():10.1f} {v.std():12.2f} {np.ptp(v):10.2f}")

    print()
    print("== 绝对位置是否随输入平移（说明必须固定 i 或只用差分） ==")
    for j in (1, 5):
        v = np.array([pos[(i, j)] for i in range(1, 9)])
        print(f"OUT{j} 绝对位置 跨 i 极差 {np.ptp(v):.1f} mm  均值 {v.mean():.1f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
