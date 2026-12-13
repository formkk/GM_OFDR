"""跳线指纹 CNN（只取跳线本体段）。

输入：以远端峰为锚，向前取 0.90 m 的原始 dB 曲线，重采样 2048 点，去均值/单位方差。
  —— 只含「输出连接器 → 跳线远端」，不含 DUT 内部路径与输入通道信息。

评测协议（防自欺）：
  * 按输入通道留出：训练 i=1..6，测试 i=7..8（测试集的路由组合训练时从未出现）；
  * 另做一次反方向留出（训练 i=2..8，测试 i=1）确认不是偶然；
  * rank-1：8 类（输出口）；另报同长度组内 4 类；
  * AUC/EER：同口 vs 异口的嵌入余弦；
  * 基线：同一输入下最近质心（余弦），用于判断 CNN 是否真的带来增益；
  * 多帧平均：把同一路由的多帧嵌入取平均后再判定。

用法：
  python src/ocs_cnn.py --dir data/ocs8x8/grid --epochs 80
"""

from __future__ import annotations

import argparse
from itertools import combinations
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

from lga50_io import parse_raw_frames
from model import FingerprintNet

STEP_M = 185.0e-6
BACK_M = 0.90
GUARD_M = 0.08
POINTS = 2048


def load_grid(root: Path):
    X, y, g = [], [], []
    for d in sorted(root.glob("out*")):
        j = int(d.name[3:])
        for rd in sorted(d.glob("route_*")):
            i = int(rd.name.split("_")[1])
            for f in sorted(rd.glob("frame_*.bin")):
                fr = parse_raw_frames(f)
                for row in fr:
                    seg = extract(row)
                    X.append(seg)
                    y.append(j)
                    g.append(i)
    return np.array(X, dtype=np.float32), np.array(y), np.array(g)


def extract(row: np.ndarray) -> np.ndarray:
    i0, i1 = int(10.7 / STEP_M), int(12.8 / STEP_M)
    far = i0 + int(np.argmax(row[i0:i1]))
    a = far - int(BACK_M / STEP_M)
    b = far - int(GUARD_M / STEP_M)
    seg = row[a:b].astype(np.float64)
    seg = np.interp(np.linspace(0, 1, POINTS), np.linspace(0, 1, seg.size), seg)
    seg -= seg.mean()
    sd = seg.std()
    return (seg / (sd + 1e-9)).astype(np.float32)


def augment(x: np.ndarray, rng: np.random.Generator, roll: bool) -> np.ndarray:
    n = x.shape[-1]
    out = x.copy()
    if rng.random() < 0.8:                       # 增益
        out += rng.normal(0, 0.15)
    if rng.random() < 0.8:                       # 倾斜
        out += rng.normal(0, 0.15) * np.linspace(-1, 1, n)
    if roll and rng.random() < 0.5:              # 平移（锚点已经对齐，默认不做）
        k = int(rng.integers(-8, 9))
        out = np.roll(out, k)
    return out


def proto_rank1(emb: np.ndarray, y: np.ndarray, ytr: np.ndarray, etr: np.ndarray,
                classes=None) -> float:
    if classes is None:
        classes = sorted(set(ytr.tolist()))
    cents = np.stack([etr[ytr == c].mean(axis=0) for c in classes])
    cents /= np.linalg.norm(cents, axis=1, keepdims=True) + 1e-9
    e = emb / (np.linalg.norm(emb, axis=1, keepdims=True) + 1e-9)
    pred = np.array(classes)[(e @ cents.T).argmax(axis=1)]
    return float((pred == y).mean())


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


class MatchedNet(torch.nn.Module):
    """匹配滤波式 1D-CNN：只有一个卷积层、无池化，等价于可学习的模板相关。

    瑞利图案的信息在「相位」上，任何全局池化都会把它平均掉；因此这里保留
    全分辨率，用每类一个可学习模板做内积（即 CNN 的第一层直接连到类别）。
    """

    def __init__(self, length: int, n_classes: int = 8) -> None:
        super().__init__()
        # 核长 = 段长：每个类别一个可学习模板，输出即模板内积（匹配滤波）
        self.conv = torch.nn.Conv1d(1, n_classes, length, bias=False)

    def forward(self, x: torch.Tensor):
        x = x - x.mean(dim=-1, keepdim=True)
        x = x / (x.norm(dim=-1, keepdim=True) + 1e-9)
        score = self.conv(x).squeeze(-1) * 20.0
        # 以「类别得分向量」作为嵌入，便于复用基于质心的 rank-1 评测
        return score, score


class SmallNet(torch.nn.Module):
    """极小 1D-CNN：约 2k 参数，用于区分「信号不足」与「参数过多」。"""

    def __init__(self, n_classes: int = 8, emb_dim: int = 64) -> None:
        super().__init__()
        self.features = torch.nn.Sequential(
            torch.nn.Conv1d(1, 16, 15, stride=2, padding=7),
            torch.nn.BatchNorm1d(16),
            torch.nn.ReLU(inplace=True),
            torch.nn.Conv1d(16, 32, 9, stride=2, padding=4),
            torch.nn.BatchNorm1d(32),
            torch.nn.ReLU(inplace=True),
        )
        self.pool = torch.nn.AdaptiveAvgPool1d(1)
        self.fc = torch.nn.Linear(32, emb_dim)
        self.head = torch.nn.Linear(emb_dim, n_classes)

    def forward(self, x: torch.Tensor):
        h = self.pool(self.features(x)).squeeze(-1)
        e = self.fc(h)
        return torch.nn.functional.normalize(e, dim=1), self.head(e)


def nt_xent(emb: torch.Tensor, labels: torch.Tensor, tau: float = 0.1) -> torch.Tensor:
    """InfoNCE：同类（同跳线）为正，异类为负。"""
    n = emb.shape[0]
    sim = emb @ emb.t() / tau
    eye = torch.eye(n, dtype=torch.bool)
    sim = sim.masked_fill(eye, -1e9)
    pos = (labels[:, None] == labels[None, :]) & ~eye
    logprob = sim - torch.logsumexp(sim, dim=1, keepdim=True)
    cnt = pos.sum(1).clamp(min=1)
    return -((logprob * pos).sum(1) / cnt).mean()


def train_ntxent(Xtr, ytr, gtr, Xte, epochs, seed, wd, P=8, K=3):
    """对比学习：每个 batch 取 P 个跳线 × K 个输入通道，强制同跳线跨输入靠近。"""
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    net = FingerprintNet(emb_dim=128, n_classes=8)
    opt = torch.optim.Adam(net.parameters(), lr=1e-3, weight_decay=wd)
    by_class = {c: np.where(ytr == c)[0] for c in sorted(set(ytr.tolist()))}
    net.train()
    for _ in range(epochs):
        for _ in range(20):
            classes = rng.choice(sorted(by_class), size=min(P, len(by_class)), replace=False)
            batch, labels = [], []
            for c in classes:
                idxs = by_class[c]
                k = min(K, len(idxs))
                for t in rng.choice(idxs, size=k, replace=False):
                    batch.append(augment(Xtr[t:t + 1], rng, False)[0])
                    labels.append(int(c))
            xb = torch.from_numpy(np.stack(batch)[:, None, :].astype(np.float32))
            emb, _ = net(xb)
            loss = nt_xent(emb, torch.tensor(labels))
            opt.zero_grad()
            loss.backward()
            opt.step()
    net.eval()
    with torch.no_grad():
        etr, _ = net(torch.from_numpy(Xtr[:, None, :]))
        ete, _ = net(torch.from_numpy(Xte[:, None, :]))
    return etr.numpy(), ete.numpy(), None


def train_once(Xtr, ytr, Xte, epochs, seed, wd, roll, small=False, mf=False):
    torch.manual_seed(seed)
    net = MatchedNet(Xtr.shape[1]) if mf else (SmallNet() if small else FingerprintNet(emb_dim=128, n_classes=8))
    opt = torch.optim.Adam(net.parameters(), lr=1e-3, weight_decay=wd)
    rng = np.random.default_rng(seed)
    xb_all = torch.from_numpy(Xtr[:, None, :])
    yb_all = torch.from_numpy(ytr - 1).long()
    net.train()
    for _ in range(epochs):
        perm = torch.randperm(len(xb_all))
        for k in range(0, len(perm), 32):
            idx = perm[k:k + 32]
            xb = np.stack([augment(xb_all[t].numpy(), rng, roll) for t in idx])
            _, logits = net(torch.from_numpy(xb.astype(np.float32)))
            loss = F.cross_entropy(logits, yb_all[idx])
            opt.zero_grad()
            loss.backward()
            opt.step()
    net.eval()
    with torch.no_grad():
        etr, _ = net(xb_all)
        ete, _ = net(torch.from_numpy(Xte[:, None, :]))
    return etr.numpy(), ete.numpy(), None


def main() -> int:
    global POINTS
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--epochs", type=int, default=80)
    ap.add_argument("--wd", type=float, default=1e-3, help="权重衰减")
    ap.add_argument("--roll", action="store_true", help="启用 ±8 点平移增强（锚点已对齐，默认关闭）")
    ap.add_argument("--points", type=int, default=2048, help="重采样点数（越小越抑制过拟合）")
    ap.add_argument("--loss", default="ce", choices=["ce", "ntxent"], help="分类交叉熵 或 对比学习")
    ap.add_argument("--small", action="store_true", help="用极小 CNN（约 2k 参数）")
    ap.add_argument("--mf", action="store_true", help="用匹配滤波式单层 CNN（无池化，保留图案相位）")
    ap.add_argument("--test-dir", default=None,
                    help="额外用该目录（route_<j>/，固定 IN1）做跨会话验证")
    args = ap.parse_args()

    POINTS = args.points

    X, y, g = load_grid(Path(args.dir))
    print(f"样本 {len(y)} 条  口 {sorted(set(y.tolist()))}  输入 {sorted(set(g.tolist()))}")

    for name, tr_ins, te_ins in (
        ("留出 i=7,8", [1, 2, 3, 4, 5, 6], [7, 8]),
        ("留出 i=1", [2, 3, 4, 5, 6, 7, 8], [1]),
    ):
        tr = np.isin(g, tr_ins)
        te = np.isin(g, te_ins)
        if args.loss == "ntxent":
            etr, ete, _ = train_ntxent(X[tr], y[tr], g[tr], X[te], args.epochs, 7, args.wd)
        else:
            etr, ete, _ = train_once(X[tr], y[tr], X[te], args.epochs, seed=7,
                                     wd=args.wd, roll=args.roll, small=args.small, mf=args.mf)
        r1 = proto_rank1(ete, y[te], y[tr], etr)
        r1_tr = proto_rank1(etr, y[tr], y[tr], etr)
        base = proto_rank1(X[te], y[te], y[tr], X[tr])

        # auc_eer 接收「距离」：越小越同源
        pos, neg = [], []
        for a, b in combinations(range(len(y[te])), 2):
            if args.mf:
                s = float(np.linalg.norm(ete[a] - ete[b]))
            else:
                s = -float(ete[a] @ ete[b] / (np.linalg.norm(ete[a]) * np.linalg.norm(ete[b]) + 1e-9))
            (pos if y[te][a] == y[te][b] else neg).append(s)
        a_, e_ = auc_eer(np.array(pos), np.array(neg))

        print(f"\n== {name} ==  训练 {tr.sum()} 测试 {te.sum()}")
        print(f"CNN  rank-1 训练 {r1_tr:.3f} / 测试 {r1:.3f}    基线(最近质心) {base:.3f}")
        print(f"AUC {a_:.3f}  EER {e_:.3f}")
        for gname, gj in (("OUT1~4(1m)", [1, 2, 3, 4]), ("OUT5~8(2m)", [5, 6, 7, 8])):
            m = np.isin(y[te], gj)
            if m.sum() and len(set(y[te][m].tolist())) > 1:
                sub = proto_rank1(ete[m], y[te][m], y[tr][np.isin(y[tr], gj)], etr[np.isin(y[tr], gj)])
                print(f"  组内 {gname} rank-1 {sub:.3f}")

        # 多帧平均（同一路由的帧嵌入取均值）
        keys = sorted({(int(gi), int(yi)) for gi, yi in zip(g[te], y[te])})
        idx = {(int(gi), int(yi)): [] for gi, yi in zip(g[te], y[te])}
        for n, (gi, yi) in enumerate(zip(g[te], y[te])):
            idx[(int(gi), int(yi))].append(n)
        avg_e, avg_y = [], []
        for k in keys:
            avg_e.append(ete[idx[k]].mean(axis=0))
            avg_y.append(k[1])
        avg_e = np.array(avg_e)
        avg_y = np.array(avg_y)
        print(f"  多帧平均后 rank-1 {proto_rank1(avg_e, avg_y, y[tr], etr):.3f}"
              f"（{len(avg_y)} 个路由样本）")

    if args.test_dir:
        Xi, yi, gi = load_grid_flat(Path(args.test_dir), 1)
        tr = np.ones(len(y), dtype=bool)
        print(f"\n== 跨会话：训练 {args.dir} 全部，测试 {args.test_dir}（{len(yi)} 帧）==")
        if args.mf:
            etr, ete, _ = train_once(X[tr], y[tr], Xi, args.epochs, seed=7,
                                     wd=args.wd, roll=args.roll, small=args.small, mf=True)
        else:
            etr, ete, _ = train_once(X[tr], y[tr], Xi, args.epochs, seed=7,
                                     wd=args.wd, roll=args.roll, small=args.small)
        print(f"CNN rank-1 {proto_rank1(ete, yi, y[tr], etr):.3f}"
              f"    基线 {proto_rank1(Xi, yi, y[tr], X[tr]):.3f}")
        keys = sorted({(int(a), int(b)) for a, b in zip(gi, yi)})
        idx = {(int(a), int(b)): [] for a, b in zip(gi, yi)}
        for n, (a, b) in enumerate(zip(gi, yi)):
            idx[(int(a), int(b))].append(n)
        avg_e = np.array([ete[idx[k]].mean(axis=0) for k in keys])
        avg_y = np.array([k[1] for k in keys])
        print(f"多帧平均后 rank-1 {proto_rank1(avg_e, avg_y, y[tr], etr):.3f}（{len(avg_y)} 个路由样本）")
    return 0


def load_grid_flat(root: Path, flat_in: int):
    X, y, g = [], [], []
    for rd in sorted(root.glob("route_*")):
        j = int(rd.name.split("_")[1])
        for f in sorted(rd.glob("frame_*.bin")):
            for row in parse_raw_frames(f):
                X.append(extract(row))
                y.append(j)
                g.append(flat_in)
    return np.array(X, dtype=np.float32), np.array(y), np.array(g)


if __name__ == "__main__":
    raise SystemExit(main())
