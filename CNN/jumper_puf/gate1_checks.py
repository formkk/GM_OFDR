# -*- coding: utf-8 -*-
"""Gate 1 复核：仅 IN1（1×8 固定）与留一路由对照。

场景：
  A. IN1_only_L    负载线 L-01~08，只用 IN1 一条路由（对应 1×8 固定）
  B. holdout_L_IN8 负载线 L-01~08，训练用 IN2~7，测试用 IN8
  C. holdout_C_OUT8 连接线 C-01~08，训练用 OUT1~7，测试用 OUT8

每个场景同时给出原始余弦基线与 1D-CNN 嵌入，便于同口径对照。
训练：轮 1-2；测试：轮 3-4。
输出：CNN/runs/jumper_puf/gate1.json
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

import cnn_denoise as cn

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")


def norm_rows(X):
    X = np.asarray(X, dtype=np.float64)
    X = X - X.mean(1, keepdims=True)
    n = np.linalg.norm(X, axis=1, keepdims=True)
    n[n == 0] = 1.0
    return X / n


def train_cnn(Xtr, ytr, args, device):
    n_cls = int(ytr.max()) + 1
    model = cn.Encoder(args.dim).to(device)
    head = nn.Linear(args.dim, n_cls).to(device)
    opt = torch.optim.Adam(list(model.parameters()) + list(head.parameters()), lr=args.lr)
    xt = torch.from_numpy(Xtr).to(device)
    yt = torch.from_numpy(ytr).to(device)
    rng = np.random.default_rng(0)
    t0 = time.time()
    for ep in range(args.epochs):
        model.train()
        head.train()
        perm = torch.randperm(len(xt), device=device)
        for s in range(0, len(xt), args.batch):
            idx = perm[s:s + args.batch]
            emb = model(cn.augment(xt[idx], rng))
            loss = F.cross_entropy(head(emb) * args.temp, yt[idx])
            opt.zero_grad()
            loss.backward()
            opt.step()
        if (ep + 1) % 20 == 0:
            print("   epoch %2d  (%.1f s)" % (ep + 1, time.time() - t0))
    return model, round(time.time() - t0, 1)


def evaluate(Ztr, Zte, ident_tr, ident_te, label):
    gen, imp = cn.pair_stats(Zte, ident_te, 20000, 11)
    auc, eer = cn.auc_eer(gen, imp)
    Z = np.vstack([Ztr, Zte])
    ids = np.concatenate([ident_tr, ident_te])
    enroll = np.concatenate([np.ones(len(Ztr), bool), np.zeros(len(Zte), bool)])
    r1 = cn.rank1(Z, ids, enroll, (1, 2, 4), 20, 11)
    out = {"auc": auc, "eer": eer, "genuine_med": float(np.median(gen)),
           "impostor_med": float(np.median(imp)),
           "genuine_p10": float(np.percentile(gen, 10)),
           "impostor_p90": float(np.percentile(imp, 90)),
           "rank1": r1}
    print("   %-10s AUC %.4f EER %.4f 同源中位 %.3f 异源中位 %.3f rank1(k=1) %.3f"
          % (label, auc, eer, out["genuine_med"], out["impostor_med"], r1[0]["rank1_mean"]))
    return out


def run_scenario(name, X, ident, train_mask, test_mask, args, device):
    print("\n== %s 训练 %d / 测试 %d ==" % (name, int(train_mask.sum()), int(test_mask.sum())))
    model, secs = train_cnn(X[train_mask], ident[train_mask] - 1, args, device)
    Ztr = cn.embedding(model, X[train_mask], device)
    Zte = cn.embedding(model, X[test_mask], device)
    cnn = evaluate(Ztr, Zte, ident[train_mask], ident[test_mask], "CNN 嵌入")

    Xn = norm_rows(np.vstack([X[train_mask], X[test_mask]]))
    base = evaluate(Xn[:len(Ztr)], Xn[len(Ztr):], ident[train_mask], ident[test_mask], "原始余弦")

    return {"train_blocks": int(train_mask.sum()), "test_blocks": int(test_mask.sum()),
            "train_seconds": secs, "cnn": cnn, "baseline": base}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "gate1.json"))
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--temp", type=float, default=10.0)
    ap.add_argument("--device", default="cpu")
    args = ap.parse_args()

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    print("device", device, "torch", torch.__version__)

    d = cn.load(os.path.abspath(args.data), args.points)
    X, rnd, inch, outch, seg = d["X"], d["round"], d["in_ch"], d["out_ch"], d["seg"]
    enroll = np.isin(rnd, [1, 2])
    query = ~enroll

    result = {"data": os.path.abspath(args.data), "epochs": args.epochs, "dim": args.dim,
              "scenarios": {}}

    m = (seg == "OUT")
    result["scenarios"]["IN1_only_L"] = run_scenario(
        "IN1_only_L", X, outch, m & (inch == 1) & enroll, m & (inch == 1) & query, args, device)

    m = (seg == "OUT")
    result["scenarios"]["holdout_L_IN8"] = run_scenario(
        "holdout_L_IN8", X, outch, m & (inch != 8) & enroll, m & (inch == 8) & query, args, device)

    m = (seg == "S2")
    result["scenarios"]["holdout_C_OUT8"] = run_scenario(
        "holdout_C_OUT8", X, inch, m & (outch != 8) & enroll, m & (outch == 8) & query, args, device)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
