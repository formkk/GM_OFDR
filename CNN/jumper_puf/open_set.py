# -*- coding: utf-8 -*-
"""开集拒识预研：留一类法（leave-one-class-out）。

对每组 8 类身份，依次把第 h 类当作"未注册"，只用其余 7 类训练；
然后在测试轮（轮 3-4）上分别统计：
  - 已知类得分（7 类，与模板取最大余弦）
  - 未知类得分（被留出的 h 类）

由两条得分分布得到：
  - 开集 AUC / EER（EER 即 FNIR = FMR 的点）
  - FNIR=1% / 5% 时的 FMR（阈值取已知得分分位）
  - 闭集 rank-1（7 类中选一）
同时给出原始余弦基线。

注意：这是"假开集"——未知类来自同一会话、同一批物理跳线，只能验证方法链路
与阈值扫描，不能作为 Gate 3 的真实开集结论。

输出：CNN/runs/jumper_puf/open_set.json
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


def train_cnn(Xtr, ytr, args, device):
    n_cls = int(ytr.max()) + 1
    model = cn.Encoder(args.dim).to(device)
    head = nn.Linear(args.dim, n_cls).to(device)
    opt = torch.optim.Adam(list(model.parameters()) + list(head.parameters()), lr=args.lr)
    xt = torch.from_numpy(Xtr).to(device)
    yt = torch.from_numpy(ytr).to(device)
    rng = np.random.default_rng(0)
    t0 = time.time()
    for _ in range(args.epochs):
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
    return model, round(time.time() - t0, 1)


def make_templates(Z, ident):
    tpl = {}
    for i in np.unique(ident):
        v = Z[ident == i].mean(0)
        tpl[int(i)] = v / (np.linalg.norm(v) + 1e-12)
    return tpl


def metrics(known, unknown, Z_known, ident_known, tpl, ids):
    known = np.asarray(known, dtype=np.float64)
    unknown = np.asarray(unknown, dtype=np.float64)
    auc, eer = cn.auc_eer(known, unknown)
    out = {"auc": auc, "eer": eer,
           "known_med": float(np.median(known)), "known_p10": float(np.percentile(known, 10)),
           "unknown_med": float(np.median(unknown)),
           "unknown_p90": float(np.percentile(unknown, 90))}
    for q in (0.01, 0.05):
        t = float(np.percentile(known, q * 100))
        out["fmr_at_fnir_%d" % int(q * 100)] = float(np.mean(unknown >= t))
    # 闭集 rank-1（只看已知类）
    if Z_known is not None:
        P = np.stack([tpl[i] for i in ids])
        S = Z_known @ P.T
        out["closed_rank1"] = float((np.array(ids)[S.argmax(1)] == ident_known).mean())
    return out


def run_group(name, X, ident, rnd, seg_name, args, device):
    enroll = np.isin(rnd, [1, 2])
    known_all = set(int(i) for i in np.unique(ident))

    cnn_folds, base_folds = [], []
    for h in sorted(known_all):
        tr = enroll & (ident != h)
        te_known = (~enroll) & (ident != h)
        te_unk = (~enroll) & (ident == h)
        ids_known = sorted(known_all - {h})

        # CNN
        remap = {i: k for k, i in enumerate(ids_known)}
        ytr = np.array([remap[int(i)] for i in ident[tr]], dtype=np.int64)
        model, secs = train_cnn(X[tr], ytr, args, device)
        Ztr = cn.embedding(model, X[tr], device)
        Zk = cn.embedding(model, X[te_known], device)
        Zu = cn.embedding(model, X[te_unk], device)
        tpl = make_templates(Ztr, ident[tr])
        P = np.stack([tpl[i] for i in ids_known])
        sk = (Zk @ P.T).max(1)
        su = (Zu @ P.T).max(1)
        m = metrics(sk, su, Zk, ident[te_known], tpl, ids_known)
        m["fold"] = h
        m["train_seconds"] = secs
        cnn_folds.append(m)

        # 原始余弦基线
        Xn = np.vstack([X[tr], X[te_known], X[te_unk]]).astype(np.float64)
        Xn = Xn - Xn.mean(1, keepdims=True)
        Xn /= (np.linalg.norm(Xn, axis=1, keepdims=True) + 1e-12)
        n1, n2 = len(Ztr), len(Zk)
        tplb = make_templates(Xn[:n1], ident[tr])
        Pb = np.stack([tplb[i] for i in ids_known])
        bk = (Xn[n1:n1 + n2] @ Pb.T).max(1)
        bu = (Xn[n1 + n2:] @ Pb.T).max(1)
        mb = metrics(bk, bu, Xn[n1:n1 + n2], ident[te_known], tplb, ids_known)
        mb["fold"] = h
        base_folds.append(mb)

        print("  fold %d  CNN AUC %.4f EER %.4f FMR@FNIR1%% %.4f rank1 %.3f"
              % (h, m["auc"], m["eer"], m["fmr_at_fnir_1"], m["closed_rank1"]))

    def summary(folds):
        keys = ("auc", "eer", "fmr_at_fnir_1", "fmr_at_fnir_5", "closed_rank1",
                "known_med", "unknown_med", "unknown_p90")
        return {k: {"mean": float(np.mean([f[k] for f in folds])),
                    "std": float(np.std([f[k] for f in folds]))} for k in keys}

    print("== %s 汇总：CNN EER %.4f±%.4f  FMR@FNIR1%% %.4f±%.4f" %
          (name, np.mean([f["eer"] for f in cnn_folds]), np.std([f["eer"] for f in cnn_folds]),
           np.mean([f["fmr_at_fnir_1"] for f in cnn_folds]),
           np.std([f["fmr_at_fnir_1"] for f in cnn_folds])))
    return {"group": name, "cnn_folds": cnn_folds, "cnn_summary": summary(cnn_folds),
            "baseline_folds": base_folds, "baseline_summary": summary(base_folds)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "open_set.json"))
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
    result = {"data": os.path.abspath(args.data), "epochs": args.epochs,
              "protocol": "leave-one-class-out; train rounds 1-2 on 7 classes; test rounds 3-4",
              "note": "假开集：未知类来自同一会话同一批物理跳线，不能作为 Gate 3 结论",
              "groups": {}}
    for name, seg_name, ident in (("C 连接线", "S2", d["in_ch"]), ("L 负载线", "OUT", d["out_ch"])):
        m = d["seg"] == seg_name
        print("\n== %s ==" % name)
        result["groups"][name] = run_group(name, d["X"][m], ident[m], d["round"][m],
                                           seg_name, args, device)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
