"""8×8 跳线本体的低频 PSD 指纹（去掉 DUT 几何依赖）。

背景：8×8 OCS 是要更换的 DUT，`6.82 m` 之前与 `8.75/10.05 m` 的峰都来自
DUT 内部路径与端口几何，不能作为身份。唯一随跳线走的是「输出端面 → 跳线
远端」这一段。本脚本只取该段，做与 feature_eval.py 同款的低频 PSD。

用法：
  python src/ocs8x8_psd.py --dir data/ocs8x8/grid --grid-mm 20
"""

from __future__ import annotations

import argparse
from itertools import combinations
from pathlib import Path

import numpy as np

from lga50_io import parse_raw_frames

STEP_M = 185.0e-6
WAVELENGTHS = [1.28, 0.64, 0.32, 0.16, 0.08, 0.04, 0.02]
BACK_M = 0.90      # 从远端峰往前取多长
GUARD_M = 0.08     # 远端保护带


def load_grid(root: Path, flat_in: int | None = None) -> dict[tuple[int, int], np.ndarray]:
    """两种布局：grid/out<j>/route_<i>/，或（flat_in 非空时）root/route_<j>/。"""
    if flat_in is not None:
        grid = {}
        for rd in sorted(root.glob("route_*")):
            j = int(rd.name.split("_")[1])
            files = sorted(rd.glob("frame_*.bin"))
            if files:
                grid[(flat_in, j)] = np.concatenate([parse_raw_frames(f) for f in files])
        return grid
    grid = {}
    for d in sorted(root.glob("out*")):
        j = int(d.name[3:])
        for rd in sorted(d.glob("route_*")):
            i = int(rd.name.split("_")[1])
            files = sorted(rd.glob("frame_*.bin"))
            if files:
                grid[(i, j)] = np.concatenate([parse_raw_frames(f) for f in files])
    return grid


def far_end_index(y: np.ndarray) -> int:
    i0, i1 = int(10.7 / STEP_M), int(12.8 / STEP_M)
    return i0 + int(np.argmax(y[i0:i1]))


def take_segment(y: np.ndarray, far: int) -> np.ndarray:
    a = far - int(BACK_M / STEP_M)
    b = far - int(GUARD_M / STEP_M)
    return y[a:b].astype(np.float64)


def block_mean(x: np.ndarray, n_out: int) -> np.ndarray:
    edges = np.linspace(0, x.size, n_out + 1).astype(int)
    return np.array([x[a:b].mean() for a, b in zip(edges[:-1], edges[1:])])


def low_psd(seg: np.ndarray, grid_mm: float, length_m: float) -> np.ndarray:
    step_m = grid_mm / 1000.0
    n_out = max(16, int(length_m / step_m))
    x = block_mean(seg, n_out)
    x = x - x.mean()
    spec = np.abs(np.fft.rfft(x * np.hanning(n_out))) ** 2
    freqs = np.fft.rfftfreq(n_out, d=step_m)
    energies = []
    for lam_hi, lam_lo in zip(WAVELENGTHS[:-1], WAVELENGTHS[1:]):
        m = (freqs >= 1.0 / lam_hi) & (freqs < 1.0 / lam_lo)
        energies.append(spec[m].sum())
    return np.log10(np.array(energies) + 1e-12)


def corr(a, b):
    a = a - a.mean()
    b = b - b.mean()
    d = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / d) if d > 0 else 0.0


def auc_eer(pos: np.ndarray, neg: np.ndarray) -> tuple[float, float]:
    scores = np.concatenate([-pos, -neg])
    labels = np.concatenate([np.ones(pos.size), np.zeros(neg.size)])
    order = np.argsort(scores)
    ranks = np.empty_like(order, dtype=float)
    ranks[order] = np.arange(1, scores.size + 1)
    p = labels == 1
    a = (ranks[p].sum() - p.sum() * (p.sum() + 1) / 2) / (p.sum() * (~p).sum())
    best = 1.0
    for t in np.unique(scores):
        far = ((scores >= t) & (~p)).sum() / (~p).sum()
        frr = ((scores < t) & p).sum() / p.sum()
        best = min(best, max(far, frr))
    return float(a), float(best)


def rank_out(feats: list[tuple[int, np.ndarray]]) -> float:
    hit = total = 0
    for c, f in feats:
        for n in range(f.shape[0]):
            same = np.concatenate([f[:n], f[n + 1:]])
            tpl = same.mean(axis=0) if same.size else f[n]
            best, bc = -9e9, None
            for c2, f2 in feats:
                t = tpl if c2 == c else f2.mean(axis=0)
                s = float(f[n] @ t) / (np.linalg.norm(f[n]) * np.linalg.norm(t) + 1e-12)
                if s > best:
                    best, bc = s, c2
            hit += int(bc == c)
            total += 1
    return hit / total


def main() -> int:
    global BACK_M
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--grid-mm", type=float, default=20.0)
    ap.add_argument("--back", type=float, default=0.90, help="从远端峰往前取的段长（m）")
    ap.add_argument("--outs", nargs="*", type=int, default=None)
    ap.add_argument("--chunks", type=int, default=0,
                    help=">0 时把每路帧数均分成若干块、块内平均后再提特征（测试多帧平均能否救回信噪比）")
    ap.add_argument("--flat-in", type=int, default=None,
                    help="根目录直接是 route_<j>/ 时，把该批数据标为固定输入 in")
    args = ap.parse_args()

    BACK_M = args.back

    grid = load_grid(Path(args.dir), args.flat_in)
    if args.outs:
        grid = {k: v for k, v in grid.items() if k[1] in args.outs}
    ins = sorted({k[0] for k in grid})
    outs = sorted({k[1] for k in grid})
    length_m = BACK_M - GUARD_M
    print(f"网格 {len(grid)} 条路由  IN={ins}  OUT={outs}  段长 {length_m:.2f} m"
          f"  网格 {args.grid_mm:.0f} mm  块数 {int(length_m / (args.grid_mm / 1000))}")

    print()
    print("== 1. 跳线本段（离远端 0.08~0.90 m）是否可见 ==")
    print(f"{'OUT':>4} {'远端mm':>9} {'底噪':>7} {'本段中位':>9} {'本段p10':>8} {'余量dB':>7}")
    rows = {}
    for j in outs:
        for i in ins[:1]:
            fr = grid[(i, j)]
            y = fr.mean(axis=0)
            far = far_end_index(y)
            floor = float(np.median(y[int(y.size * 0.85):]))
            seg = take_segment(y, far)
            rows[j] = (far, floor, seg)
            print(f"{j:>4} {far * STEP_M * 1000:9.1f} {floor:7.1f}"
                  f" {np.median(seg):9.1f} {np.percentile(seg, 10):8.1f}"
                  f" {np.median(seg) - floor:7.1f}")

    print()
    print("== 2. 低频 PSD 特征：同口（跨输入）vs 异口 ==")
    feats: dict[tuple[int, int], np.ndarray] = {}
    for (i, j), fr in grid.items():
        if args.chunks > 0:
            groups = [g for g in np.array_split(np.arange(fr.shape[0]), args.chunks) if g.size]
            samples = [fr[g].mean(axis=0) for g in groups]
        else:
            samples = list(fr)
        feats[(i, j)] = np.stack(
            [low_psd(take_segment(s, far_end_index(s)), args.grid_mm, length_m) for s in samples])
    allf = np.concatenate([feats[k] for k in feats])
    mu, sd = allf.mean(axis=0), allf.std(axis=0) + 1e-12
    feats = {k: (v - mu) / sd for k, v in feats.items()}

    pos, neg = [], []
    for j in outs:
        for i1, i2 in combinations(ins, 2):
            a, b = feats[(i1, j)], feats[(i2, j)]
            for x in a:
                for y2 in b:
                    pos.append(np.linalg.norm(x - y2))
    for j1, j2 in combinations(outs, 2):
        for i in ins:
            a, b = feats[(i, j1)], feats[(i, j2)]
            for x in a:
                for y2 in b:
                    neg.append(np.linalg.norm(x - y2))
    a_, e_ = auc_eer(np.array(pos), np.array(neg))
    print(f"同口(跨输入) 距离 {np.mean(pos):.3f}   异口 距离 {np.mean(neg):.3f}")
    print(f"AUC {a_:.3f}   EER {e_:.3f}")

    print()
    print("== 3. 识别 ==")
    print(f"{'分组':16} rank-1")
    allents = [(j, np.concatenate([feats[(i, j)] for i in ins])) for j in outs]
    print(f"{'8 类输出口':16} {rank_out(allents):.3f}")
    for name, gj in {"OUT1~4(1m)": [1, 2, 3, 4], "OUT5~8(2m)": [5, 6, 7, 8]}.items():
        gj = [j for j in gj if j in outs]
        if len(gj) < 2:
            continue
        ents = [(j, np.concatenate([feats[(i, j)] for i in ins])) for j in gj]
        print(f"{name:16} {rank_out(ents):.3f}")

    print()
    print("== 4. 原始本段跨帧重复性（同口同输入） ==")
    same = []
    for (i, j), fr in grid.items():
        far = far_end_index(fr.mean(axis=0))
        segs = [take_segment(f, far) for f in fr]
        for x in range(len(segs)):
            for y2 in range(x + 1, len(segs)):
                same.append(corr(segs[x], segs[y2]))
    print(f"同口同输入跨帧相关 中位 {np.median(same):+.3f}  p10 {np.percentile(same, 10):+.3f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
