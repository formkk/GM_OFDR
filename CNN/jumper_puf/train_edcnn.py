# -*- coding: utf-8 -*-
"""步 3：EDCNN 度量学习 + 留一跳线交叉验证。

训练：只用 S2（8 根 2 m UPC 跳线），单帧输入，batch-hard 三元组。
验证：8 折留一跳线——训练 7 类，留出 1 类当未知；报已知类 rank-1 与未知检测 AUC。
最终：8 类全量训练一次，零样本迁移到 OUT 两组（测试 A/B）。

用法：
    python train_edcnn.py --folds 8 --steps 400 --final-steps 600
输出：CNN/runs/jumper_puf/edcnn.json + model.pt
"""

from __future__ import annotations

import argparse
import json
import os
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

import dataset as D

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")


class MSBlock(nn.Module):
    """多尺度深度可分离卷积块：三个分支并联后 1×1 融合，再最大池化降采样。"""

    def __init__(self, cin, cout, ks=(5, 9, 17), ds=(1, 2, 4), stride=2):
        super().__init__()
        self.branches = nn.ModuleList([
            nn.Sequential(
                nn.Conv1d(cin, cin, k, padding=d * (k // 2), dilation=d, groups=cin, bias=False),
                nn.BatchNorm1d(cin), nn.GELU())
            for k, d in zip(ks, ds)])
        self.merge = nn.Sequential(
            nn.Conv1d(cin * len(ks), cout, 1, bias=False),
            nn.BatchNorm1d(cout), nn.GELU())
        self.pool = nn.AvgPool1d(stride)

    def forward(self, x):
        y = torch.cat([b(x) for b in self.branches], 1)
        return self.pool(self.merge(y))


class EDCNN(nn.Module):
    def __init__(self, emb=96):
        super().__init__()
        self.stem = nn.Sequential(
            nn.Conv1d(1, 16, 15, stride=4, padding=7, bias=False),
            nn.BatchNorm1d(16), nn.GELU())
        self.b1 = MSBlock(16, 32, (5, 9, 17), (1, 2, 4))
        self.b2 = MSBlock(32, 64, (5, 9, 17), (1, 2, 4))
        self.b3 = MSBlock(64, 96, (5, 9, 17), (2, 4, 8))
        self.b4 = MSBlock(96, 128, (5, 9, 17), (4, 8, 16))
        self.head = nn.Linear(128, emb)

    def forward(self, x):
        y = self.b4(self.b3(self.b2(self.b1(self.stem(x)))))
        return F.normalize(self.head(y.mean(-1)), dim=1)


def receptive_field():
    r, j = 1, 1
    for k, s, d in ((15, 4, 1), (17, 2, 4), (17, 2, 4), (17, 2, 8), (17, 2, 16)):
        r += (k - 1) * d * j
        j *= s
    return r


def batch_hard_triplet(e, y, margin=0.3):
    dist = 1.0 - e @ e.t()
    same = y[:, None] == y[None, :]
    eye = torch.eye(len(y), dtype=torch.bool, device=y.device)
    pos = dist.masked_fill(~same | eye, -1e9).max(1).values
    neg = dist.masked_fill(same, 1e9).min(1).values
    return F.relu(pos - neg + margin).mean()


def augment(xb, rng):
    out = []
    for i in range(xb.shape[0]):
        v = xb[i]
        s = int(rng.integers(-4, 5))
        if s:
            v = torch.roll(v, s, dims=-1)
        out.append(v * float(rng.uniform(0.95, 1.05)))
    return torch.stack(out)


def train_model(X, y, ids, steps, k, seed, lr=1e-3, log=False, device="cpu"):
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    device = torch.device(device)
    model = EDCNN().to(device)
    centers = nn.Parameter(torch.randn(len(ids), 96, device=device))
    opt = torch.optim.AdamW(list(model.parameters()) + [centers], lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=1e-4)
    pools = {i: np.flatnonzero(y == i) for i in ids}
    model.train()
    t0 = time.time()
    for step in range(steps):
        pick = np.concatenate([rng.choice(pools[i], k, replace=False) for i in ids])
        xb = torch.from_numpy(X[pick]).unsqueeze(1)
        yb = torch.from_numpy(np.concatenate([np.full(k, n) for n in range(len(ids))])).long()
        xb = augment(xb, rng).to(device)
        yb = yb.to(device)
        e = model(xb)
        loss = batch_hard_triplet(e, yb) + 0.5 * F.cross_entropy(16.0 * (e @ centers.t()), yb)
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 100 == 0:
            print("    step %d/%d loss=%.4f  %.1fs" % (step + 1, steps, loss.item(), time.time() - t0))
    model.eval()
    return model


@torch.no_grad()
def embed(model, X, idx, batch=512):
    dev = next(model.parameters()).device
    out = []
    for s in range(0, len(idx), batch):
        part = torch.from_numpy(X[idx[s:s + batch]]).unsqueeze(1).to(dev)
        out.append(model(part).cpu().numpy())
    return np.concatenate(out).astype(np.float64)


def evaluate(model, b, seg, ids, ks=(1, 2, 4, 8, 32), unknown=None, trials=8):
    def proto(pool, k, n, seed):
        rng = np.random.default_rng(seed)
        order = rng.permutation(len(pool))
        out = []
        for t in range(n):
            part = pool[order[t * k:(t + 1) * k]]
            if len(part) < k:
                break
            e = embed(model, b.X, part).mean(0)
            out.append(e / (np.linalg.norm(e) + 1e-12))
        return out

    rows = []
    for k in ks:
        P0 = {i: b.select(seg, 0, i) for i in ids}
        Q0 = {i: b.select(seg, 1, i) for i in ids}
        n = min(min(len(v) for v in P0.values()), min(len(v) for v in Q0.values()))
        n_tr = int(min(trials, n // k))
        if n_tr < 1:
            continue
        protos = {i: proto(P0[i], k, n_tr, seed=k + i) for i in ids}
        queries = {i: proto(Q0[i], k, n_tr, seed=k + 100 + i) for i in ids}
        accs, gen, imp = [], [], []
        for t in range(n_tr):
            P = np.stack([protos[i][t] for i in ids])
            Q = np.stack([queries[i][t] for i in ids])
            S = Q @ P.T
            accs.append(float((S.argmax(1) == np.arange(len(ids))).mean()))
            gen.extend(np.diag(S).tolist())
            imp.extend(S[~np.eye(len(ids), dtype=bool)].tolist())
        row = {"k": k, "trials": n_tr, "rank1": float(np.mean(accs)),
               "rank1_std": float(np.std(accs)), "chance": 1.0 / len(ids)}
        if unknown is not None:
            qp = b.select(seg, 1, unknown)
            n_tr2 = max(1, min(8, len(qp) // k))
            q = proto(qp, k, n_tr2, seed=999 + k)
            P = np.stack([protos[i][0] for i in ids])
            unk = np.array([float((u @ P.T).max()) for u in q])
            row["auc"], row["eer"] = D.auc_eer(gen, unk)
        rows.append(row)
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--folds", type=int, default=8)
    ap.add_argument("--steps", type=int, default=1600)
    ap.add_argument("--final-steps", type=int, default=2000)
    ap.add_argument("--lr", type=float, default=2e-3)
    ap.add_argument("--k", type=int, default=6)
    args = ap.parse_args()

    os.makedirs(OUT, exist_ok=True)
    torch.set_num_threads(max(1, os.cpu_count() // 2))
    b = D.load()
    m = b.seg == "S2"
    X, y = b.X[m], b.ident[m]
    sub = D.Bundle(X=X, seg=b.seg[m], session=b.session[m], ident=b.ident[m],
                   window=b.window[m], round=b.round[m], frame=b.frame[m])
    print("S2 样本 %d，模型参数 %d，感受野 %d 点" % (len(X), sum(p.numel() for p in EDCNN().parameters()),
                                                receptive_field()))

    ids_all = list(range(1, 9))
    folds = []
    t0 = time.time()
    for h in ids_all[:args.folds]:
        train_ids = [i for i in ids_all if i != h]
        model = train_model(X, y, train_ids, args.steps, args.k, seed=h, lr=args.lr, log=True)
        known = evaluate(model, sub, "S2", train_ids, ks=(1, 2, 4, 8, 32), unknown=h, trials=8)
        folds.append({"held_out": h, "known": known})
        print("  fold %d：留出 id=%d  " % (len(folds), h) +
              "  ".join("k=%d r1=%.3f auc=%.3f" % (r["k"], r["rank1"], r.get("auc", float("nan")))
                        for r in known) + "  %.0fs" % (time.time() - t0))

    print("\n训练全量 8 类…")
    final = train_model(X, y, ids_all, args.final_steps, args.k, seed=123, lr=args.lr, log=True)
    torch.save({"state_dict": final.state_dict(), "emb": 96}, os.path.join(OUT, "model.pt"))

    result = {
        "params": sum(p.numel() for p in final.parameters()),
        "receptive_field": receptive_field(),
        "steps": args.steps, "final_steps": args.final_steps, "pk_k": args.k,
        "folds": folds,
        "final": {},
    }
    for name, seg, ids in (("S2 (8 类)", "S2", ids_all),
                           ("OUT 2 m APC (4 类)", "OUT", [5, 6, 7, 8]),
                           ("OUT 1 m APC (4 类)", "OUT", [1, 2, 3, 4])):
        rows = evaluate(final, b, seg, ids)
        result["final"][name] = rows
        print("  %-20s " % name + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"]) for r in rows))

    with open(os.path.join(OUT, "edcnn.json"), "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", os.path.join(OUT, "edcnn.json"))


if __name__ == "__main__":
    main()
