# -*- coding: utf-8 -*-
"""原型训练 + 原型余弦打分（最短路径）。

训练：每类抽 K 个支撑块求原型，其余块按余弦 logits 做交叉熵。
推理：注册原型 = 该类全部训练块嵌入均值；查询块余弦取最大。
评估：跨会话 rank-1（k=1/2/4）、AUC/EER；可选未知集（开集）。

用法：
  python proto_train.py --train <A> --test <B> [--unknown <U>]
输出：CNN/runs/jumper_puf/proto_<日期>.json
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
import gate1_checks as g1

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")


def split_support(ident, support, seed=7):
    rng = np.random.default_rng(seed)
    sup = np.zeros(len(ident), dtype=bool)
    for i in np.unique(ident):
        idx = np.flatnonzero(ident == i)
        rng.shuffle(idx)
        sup[idx[:support]] = True
    return sup


def embed(model, X, device):
    return cn.embedding(model, X, device)


def train_proto(Xtr, ytr, args, device):
    torch.manual_seed(0)
    model = cn.Encoder(args.dim).to(device)
    opt = torch.optim.Adam(model.parameters(), lr=args.lr)
    sup = split_support(ytr, args.support)
    Xs = torch.from_numpy(Xtr[sup]).to(device)
    ys = torch.from_numpy(ytr[sup]).to(device)
    Xq = torch.from_numpy(Xtr[~sup]).to(device)
    yq = torch.from_numpy(ytr[~sup]).to(device)
    rng = np.random.default_rng(0)
    t0 = time.time()
    for _ in range(args.epochs):
        model.train()
        with torch.no_grad():
            es = model(Xs)
            classes = torch.unique(ys)
            proto = torch.stack([es[ys == c].mean(0) for c in classes])
            proto = F.normalize(proto, dim=1)
        perm = torch.randperm(len(Xq), device=device)
        for s in range(0, len(Xq), args.batch):
            idx = perm[s:s + args.batch]
            e = model(cn.augment(Xq[idx], rng))
            logits = args.scale * (e @ proto.T)
            pos = torch.searchsorted(classes, yq[idx])
            loss = F.cross_entropy(logits, pos)
            opt.zero_grad()
            loss.backward()
            opt.step()
    return model, round(time.time() - t0, 1)


def proto_scores(Z, ident):
    tpl, ids = [], []
    for i in np.unique(ident):
        v = Z[ident == i].mean(0)
        tpl.append(v / (np.linalg.norm(v) + 1e-12))
        ids.append(int(i))
    return np.stack(tpl), ids


def open_metrics(known, unknown, ids):
    known = np.asarray(known, float)
    unknown = np.asarray(unknown, float)
    auc, eer = cn.auc_eer(known, unknown)
    out = {"auc": auc, "eer": eer,
           "known_med": float(np.median(known)), "known_p10": float(np.percentile(known, 10)),
           "unknown_med": float(np.median(unknown)),
           "unknown_p90": float(np.percentile(unknown, 90))}
    for q in (1, 5):
        t = float(np.percentile(known, q))
        out["fmr_at_fnir_%d" % q] = float(np.mean(unknown >= t))
    return out


def run_group(name, train, test, unknown, ident_key, seg_name, args, device):
    Xtr = train["X"][train["seg"] == seg_name]
    ytr = train[ident_key][train["seg"] == seg_name]
    Xte = test["X"][test["seg"] == seg_name]
    yte = test[ident_key][test["seg"] == seg_name]
    print("\n== %s 训练 %d / 测试 %d ==" % (name, len(Xtr), len(Xte)))

    model, secs = train_proto(Xtr, ytr, args, device)
    Ztr = embed(model, Xtr, device)
    Zte = embed(model, Xte, device)
    P, ids = proto_scores(Ztr, ytr)

    # 闭集
    S = Zte @ P.T
    accs = []
    for k in (1, 2, 4):
        rng = np.random.default_rng(11 + k)
        by = {i: np.flatnonzero(yte == i) for i in ids}
        n = min(min(len(v) // k for v in by.values()), 20)
        hits = 0
        for _ in range(n):
            Q = np.stack([Zte[rng.choice(by[i], k, replace=False)].mean(0) for i in ids])
            Q /= (np.linalg.norm(Q, axis=1, keepdims=True) + 1e-12)
            hits += int(((Q @ P.T).argmax(1) == np.arange(len(ids))).sum())
        accs.append({"k": k, "trials": n, "rank1": hits / max(1, n * len(ids))})

    gen = S[np.arange(len(yte)), [ids.index(int(v)) for v in yte]]
    mask = np.ones_like(S, dtype=bool)
    mask[np.arange(len(yte)), [ids.index(int(v)) for v in yte]] = False
    imp = S[mask]
    auc, eer = cn.auc_eer(gen, imp)
    print("   闭集 AUC %.4f EER %.4f rank1 %s" %
          (auc, eer, ["k=%d:%.3f" % (r["k"], r["rank1"]) for r in accs]))

    result = {"train_blocks": int(len(Xtr)), "test_blocks": int(len(Xte)),
              "train_seconds": secs, "closed": {
                  "auc": auc, "eer": eer,
                  "genuine_med": float(np.median(gen)),
                  "impostor_med": float(np.median(imp)),
                  "rank1": accs}}

    if unknown is not None:
        Xu = unknown["X"][unknown["seg"] == seg_name]
        Zu = embed(model, Xu, device)
        Su = Zu @ P.T
        su = Su.max(1)
        m = open_metrics(gen, su, ids)
        arg = Su.argmax(1)
        dist = {str(ids[j]): int((arg == j).sum()) for j in range(len(ids))}
        m["unknown_to_id"] = dist
        result["open"] = m
        print("   开集 AUC %.4f EER %.4f FMR@FNIR1%% %.3f 分布 %s" %
              (m["auc"], m["eer"], m["fmr_at_fnir_1"], dist))
    return result


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--train", required=True)
    ap.add_argument("--test", required=True)
    ap.add_argument("--unknown", default=None)
    ap.add_argument("--out", default=os.path.join(OUT, "proto_eval.json"))
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--scale", type=float, default=16.0)
    ap.add_argument("--support", type=int, default=32)
    ap.add_argument("--device", default="cpu")
    args = ap.parse_args()

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    print("device", device, "torch", torch.__version__)
    train = cn.load(os.path.abspath(args.train), args.points)
    test = cn.load(os.path.abspath(args.test), args.points)
    unknown = cn.load(os.path.abspath(args.unknown), args.points) if args.unknown else None

    result = {"train": os.path.abspath(args.train), "test": os.path.abspath(args.test),
              "unknown": os.path.abspath(args.unknown) if args.unknown else None,
              "epochs": args.epochs, "scale": args.scale, "support": args.support,
              "groups": {}}
    for name, key, seg in (("C 连接线", "in_ch", "S2"), ("L 负载线", "out_ch", "OUT")):
        result["groups"][name] = run_group(name, train, test, unknown, key, seg, args, device)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
