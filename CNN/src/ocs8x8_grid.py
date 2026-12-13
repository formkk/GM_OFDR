"""8×8 OUT 口指纹：路由网格分析（分离「输入通道 i」「输出口 j」「(i,j) 路由」）。

读取 grid/out<j>/route_<i>/ 下的原始曲线，输出：
1. 各结构峰位对 i / j 的方差贡献；
2. 留一帧 rank-1：64 类路由 / 8 类输出口 / 8 类输入通道。

用法：
  python src/ocs8x8_grid.py --dir data/ocs8x8/grid
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from lga50_io import parse_raw_frames

STEP_M = 185.0e-6
WINDOWS = {
    "5.70~6.60": (5.70, 6.60),
    "7.00~8.30": (7.00, 8.30),
    "9.20~9.90": (9.20, 9.90),
}
PEAK_WINDOWS = {
    "3.43": (3.25, 3.60),
    "5.53": (5.35, 5.70),
    "6.82": (6.60, 7.00),
    "8.75": (8.40, 9.20),
    "10.05": (9.70, 10.50),
    "11.1/12.1": (10.70, 12.70),
}


def corr(a: np.ndarray, b: np.ndarray) -> float:
    a = a - a.mean()
    b = b - b.mean()
    den = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / den) if den > 0 else 0.0


def load_grid(root: Path) -> dict[tuple[int, int], np.ndarray]:
    grid: dict[tuple[int, int], np.ndarray] = {}
    for d in sorted(root.glob("out*")):
        j = int(d.name[3:])
        for rd in sorted(d.glob("route_*")):
            i = int(rd.name.split("_")[1])
            files = sorted(rd.glob("frame_*.bin"))
            if not files:
                continue
            grid[(i, j)] = np.concatenate([parse_raw_frames(f) for f in files])
    return grid


def peak_pos(fr: np.ndarray, lo: float, hi: float) -> float:
    y = fr.mean(axis=0)
    i0, i1 = int(lo / STEP_M), int(hi / STEP_M)
    idx = i0 + int(np.argmax(y[i0:i1]))
    seg = y[idx - 3:idx + 4]
    k = int(np.argmax(seg))
    if 0 < k < seg.size - 1:
        a, b, c = seg[k - 1], seg[k], seg[k + 1]
        den = a - 2 * b + c
        off = 0.5 * (a - c) / den if den != 0 else 0.0
    else:
        off = 0.0
    return (idx - 3 + k + off) * STEP_M * 1000.0


def variance_split(pos: np.ndarray) -> tuple[float, float, float]:
    """pos[i-1, j-1] → (i 贡献, j 贡献, 残差) 的方差占比。"""
    n_i, n_j = pos.shape
    grand = pos.mean()
    ss_tot = ((pos - grand) ** 2).sum()
    ss_i = n_j * ((pos.mean(axis=1) - grand) ** 2).sum()
    ss_j = n_i * ((pos.mean(axis=0) - grand) ** 2).sum()
    resid = max(ss_tot - ss_i - ss_j, 0.0)
    if ss_tot <= 0:
        return 0.0, 0.0, 0.0
    return ss_i / ss_tot, ss_j / ss_tot, resid / ss_tot


def rank1(entries: list[tuple[int, np.ndarray]], win: tuple[float, float]) -> float:
    """entries=[(类别号, 该路由所有帧)]；留一帧，模板 = 同类其余帧均值。"""
    i0, i1 = int(win[0] / STEP_M), int(win[1] / STEP_M)
    seg = [(c, f[:, i0:i1]) for c, f in entries]
    hit = total = 0
    for c, f in seg:
        for n in range(f.shape[0]):
            same = np.concatenate([f[:n], f[n + 1:]]) if f.shape[0] > 1 else f[:n]
            tpl = same.mean(axis=0) if same.size else f[n]
            best, best_c = -2.0, None
            for c2, f2 in seg:
                if c2 == c:
                    t = tpl
                else:
                    t = f2.mean(axis=0)
                s = corr(f[n], t)
                if s > best:
                    best, best_c = s, c2
            if best_c == c:
                hit += 1
            total += 1
    return hit / total


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    args = ap.parse_args()

    grid = load_grid(Path(args.dir))
    ins = sorted({k[0] for k in grid})
    outs = sorted({k[1] for k in grid})
    print(f"网格 {len(grid)} 条路由  IN={ins}  OUT={outs}")

    print()
    print("== 1. 结构峰位：i（输入）与 j（输出）各解释多少方差 ==")
    print(f"{'峰窗口(m)':12} {'均值mm':>9} {'跨i极差':>8} {'跨j极差':>8} {'i占比':>7} {'j占比':>7} {'残差':>7}")
    for name, (lo, hi) in PEAK_WINDOWS.items():
        pos = np.zeros((len(ins), len(outs)))
        for a, i in enumerate(ins):
            for b, j in enumerate(outs):
                pos[a, b] = peak_pos(grid[(i, j)], lo, hi)
        vi, vj, vr = variance_split(pos)
        print(f"{name:12} {pos.mean():9.2f} {np.ptp(pos.mean(axis=1)):8.2f}"
              f" {np.ptp(pos.mean(axis=0)):8.2f} {vi:7.2f} {vj:7.2f} {vr:7.2f}")

    print()
    print("== 2. 留一帧最邻近 rank-1 ==")
    for name, win in WINDOWS.items():
        route = [(i * 10 + j, grid[(i, j)]) for (i, j) in grid]
        by_out = [(j, np.concatenate([grid[(i, j)] for i in ins])) for j in outs]
        by_in = [(i, np.concatenate([grid[(i, j)] for j in outs])) for i in ins]
        print(f"{name:12} 路由(64类) {rank1(route, win):.3f}"
              f"   输出口(8类,输入变化) {rank1(by_out, win):.3f}"
              f"   输入通道(8类,输出变化) {rank1(by_in, win):.3f}")

    print()
    print("== 3. 同长度组内 4 类（真正的难点） ==")
    groups = {"OUT1~4(1m)": [1, 2, 3, 4], "OUT5~8(2m)": [5, 6, 7, 8]}
    for name, win in WINDOWS.items():
        line = f"{name:12}"
        for gname, gj in groups.items():
            gj = [j for j in gj if j in outs]
            if len(gj) < 2:
                continue
            entries = [(j, np.concatenate([grid[(i, j)] for i in ins])) for j in gj]
            line += f"  {gname} {rank1(entries, win):.3f}"
        print(line)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
