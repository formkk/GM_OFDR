# -*- coding: utf-8 -*-
"""步 1：映讯 only 的无标签预训练（两种目标），冻结编码器后评估。

denoise      ：单帧 → 同路由其余 7 帧均值（留一，避免恒等映射），余弦损失
contrastive  ：同跳线、不同路由的两帧作正对（NT-Xent），迫使编码器丢掉路由/设备成分

两个目标都用 8 折留一跳线：训练对只用 7 个身份，评估留出身份作未知。
用法：
    python pretrain.py --objective contrastive --folds 8 --steps 900
输出：CNN/runs/jumper_puf/pretrain_<objective>.json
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
import train_edcnn as T

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")
ID_ORDER = list(range(1, 9))


def group_sums(b):
    n = int(b.group.max()) + 1
    sums = np.zeros((n, D.NPTS), dtype=np.float32)
    cnt = np.zeros(n, dtype=np.int64)
    for g in range(n):
        idx = np.flatnonzero(b.group == g)
        if len(idx):
            sums[g] = b.X[idx].sum(0)
            cnt[g] = len(idx)
    return sums, cnt


def route_pools(b, ids):
    """每个身份 -> 该身份下各路由组的帧索引列表。"""
    pool = {}
    for i in ids:
        idx = np.flatnonzero((b.seg == "S2") & (b.ident == i))
        pool[i] = [idx[b.group[idx] == g] for g in np.unique(b.group[idx])]
    return pool


def nt_xent(z, tau=0.1):
    n = z.shape[0] // 2
    sim = z @ z.t() / tau
    sim.fill_diagonal_(-1e9)
    target = torch.cat([torch.arange(n, 2 * n), torch.arange(0, n)])
    return F.cross_entropy(sim, target)


def pretrain_contrastive(b, ids, steps, k, seed, lr=1e-3, log=False):
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    model = T.EDCNN()
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=1e-4)
    pools = route_pools(b, ids)
    model.train()
    t0 = time.time()
    for step in range(steps):
        a_idx, p_idx = [], []
        for i in ids:
            gs = pools[i]
            for _ in range(k):
                x, y = rng.integers(len(gs)), rng.integers(len(gs))
                while y == x:
                    y = rng.integers(len(gs))
                a_idx.append(int(rng.choice(gs[x])))
                p_idx.append(int(rng.choice(gs[y])))
        idx = np.array(a_idx + p_idx)
        xb = T.augment(torch.from_numpy(b.X[idx]).unsqueeze(1), rng)
        loss = nt_xent(model(xb))
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 200 == 0:
            print("    step %d/%d loss=%.4f  %.1fs" % (step + 1, steps, loss.item(), time.time() - t0))
    model.eval()
    return model


def pretrain_denoise(b, ids, steps, k, seed, lr=1e-3, log=False):
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    model = T.EDCNN()
    head = nn.Linear(96, D.NPTS)
    opt = torch.optim.AdamW(list(model.parameters()) + list(head.parameters()), lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=1e-4)
    sums, cnt = group_sums(b)
    pools = {i: np.flatnonzero((b.seg == "S2") & (b.ident == i)) for i in ids}
    model.train()
    t0 = time.time()
    for step in range(steps):
        pick = np.concatenate([rng.choice(pools[i], k, replace=False) for i in ids])
        target = (sums[b.group[pick]] - b.X[pick]) / np.maximum(cnt[b.group[pick]] - 1, 1)[:, None]
        target = target - target.mean(1, keepdims=True)
        target /= np.linalg.norm(target, axis=1, keepdims=True) + 1e-12
        xb = T.augment(torch.from_numpy(b.X[pick]).unsqueeze(1), rng)
        yb = torch.from_numpy(target)
        pred = F.normalize(head(model(xb)), dim=1)
        loss = (1.0 - F.cosine_similarity(pred, yb, dim=1)).mean()
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 200 == 0:
            print("    step %d/%d loss=%.4f  %.1fs" % (step + 1, steps, loss.item(), time.time() - t0))
    model.eval()
    return model


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--objective", choices=("contrastive", "denoise"), default="contrastive")
    ap.add_argument("--folds", type=int, default=8)
    ap.add_argument("--steps", type=int, default=900)
    ap.add_argument("--final-steps", type=int, default=1200)
    ap.add_argument("--k", type=int, default=6)
    ap.add_argument("--lr", type=float, default=1e-3)
    args = ap.parse_args()

    os.makedirs(OUT, exist_ok=True)
    torch.set_num_threads(max(1, os.cpu_count() // 2))
    b = D.load()
    train_fn = pretrain_contrastive if args.objective == "contrastive" else pretrain_denoise

    folds = []
    t0 = time.time()
    for h in ID_ORDER[:args.folds]:
        train_ids = [i for i in ID_ORDER if i != h]
        model = train_fn(b, train_ids, args.steps, args.k, seed=h, lr=args.lr, log=True)
        rows = T.evaluate(model, b, "S2", train_ids, ks=(1, 2, 4, 8, 32), unknown=h, trials=8)
        folds.append({"held_out": h, "known": rows})
        print("  fold %d：留出 id=%d  " % (len(folds), h) +
              "  ".join("k=%d r1=%.3f auc=%.3f" % (r["k"], r["rank1"], r.get("auc", float("nan")))
                        for r in rows) + "  %.0fs" % (time.time() - t0))

    print("\n全量 8 类再预训练一次…")
    final = train_fn(b, ID_ORDER, args.final_steps, args.k, seed=321, lr=args.lr, log=True)
    torch.save({"state_dict": final.state_dict(), "objective": args.objective},
               os.path.join(OUT, "pretrain_%s.pt" % args.objective))

    summary = {}
    for name, seg, ids in (("S2 (8 类)", "S2", ID_ORDER),
                           ("OUT 2 m APC (4 类)", "OUT", [5, 6, 7, 8]),
                           ("OUT 1 m APC (4 类)", "OUT", [1, 2, 3, 4])):
        rows = T.evaluate(final, b, seg, ids)
        summary[name] = rows
        print("  %-20s " % name + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"]) for r in rows))

    agg = {}
    for k in (1, 2, 4, 8, 32):
        vals = [r["rank1"] for f in folds for r in f["known"] if r["k"] == k]
        aucs = [r.get("auc") for f in folds for r in f["known"] if r["k"] == k]
        if vals:
            agg[k] = {"rank1": float(np.mean(vals)), "auc": float(np.nanmean(aucs))}
    print("\n8 折均值：" + "  ".join("k=%d r1=%.3f auc=%.3f" % (k, v["rank1"], v["auc"])
                                 for k, v in agg.items()))

    with open(os.path.join(OUT, "pretrain_%s.json" % args.objective), "w", encoding="utf-8") as f:
        json.dump({"objective": args.objective, "steps": args.steps, "folds": folds,
                   "cv_mean": agg, "final": summary}, f, ensure_ascii=False, indent=2)
    print("写出", os.path.join(OUT, "pretrain_%s.json" % args.objective))


if __name__ == "__main__":
    main()
