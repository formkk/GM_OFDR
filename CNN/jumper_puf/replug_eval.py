# -*- coding: utf-8 -*-
"""历史重插验证：11-18 注册 → 11-19 重插后查询（C-01-U~C-08-U）。

用途：在无设备条件下补 Gate 2 的“重插”维度。
打分：原型余弦 + 帧内块中位数（与 SDD v0.4 一致）。
输出：CNN/runs/jumper_puf/replug_1118_1119.json
"""

from __future__ import annotations

import argparse
import json
import os

import numpy as np
import torch

import cnn_denoise as cn
import proto_train as pt

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")


def frame_keys(d):
    return np.stack([d["round"], d["in_ch"], d["out_ch"], d["frame"]], axis=1)


def frame_eval(Z, ident, fkey, P, ids):
    """帧内中位数打分：返回帧级 (score, pred, label, 每帧所有类分数)。"""
    _, inv = np.unique(fkey, axis=0, return_inverse=True)
    rows, labs = [], []
    for g in np.unique(inv):
        m = inv == g
        rows.append(np.median(Z[m] @ P.T, axis=0))
        labs.append(int(np.bincount(ident[m] - 1).argmax() + 1))
    S = np.stack(rows)
    pred = np.array(ids)[S.argmax(1)]
    lab = np.array(labs)
    return S.max(1), pred, lab, S


def rank1(fkey, Z, ident, P, ids, seed=11, trials=20):
    _, inv = np.unique(fkey, axis=0, return_inverse=True)
    frames = []
    for g in np.unique(inv):
        m = inv == g
        frames.append((np.median(Z[m] @ P.T, axis=0),
                       int(np.bincount(ident[m] - 1).argmax() + 1)))
    S = np.stack([f[0] for f in frames])
    lab = np.array([f[1] for f in frames])
    rng = np.random.default_rng(seed)
    hit = tot = 0
    by = {i: np.flatnonzero(lab == i) for i in ids}
    n = min(min(len(v) for v in by.values()), trials)
    for _ in range(n):
        q = np.stack([S[rng.choice(by[i])] for i in ids])
        hit += int((np.array(ids)[q.argmax(1)] == np.array(ids)).sum())
        tot += len(ids)
    return hit / max(1, tot), n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--session-a", required=True)
    ap.add_argument("--session-b", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "replug_1118_1119.json"))
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--scale", type=float, default=16.0)
    ap.add_argument("--support", type=int, default=32)
    ap.add_argument("--device", default="cpu")
    ap.add_argument("--same-session", action="store_true",
                    help="会话内对照：轮 1-2 注册、轮 3-4 查询")
    args = ap.parse_args()

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    a = cn.load(os.path.abspath(args.session_a), args.points)
    b = cn.load(os.path.abspath(args.session_b), args.points)
    if args.same_session:
        b = a
        train_mask = np.isin(a["round"], [1, 2])
        test_mask = np.isin(a["round"], [3, 4])
    else:
        train_mask = np.ones(len(a["X"]), bool)
        test_mask = np.ones(len(b["X"]), bool)
    result = {"session_a": os.path.abspath(args.session_a),
              "session_b": os.path.abspath(args.session_b), "groups": {}}

    for name, key, seg in (("C 连接线", "in_ch", "S2"), ("L 负载线", "out_ch", "OUT")):
        ma = (a["seg"] == seg) & train_mask
        mb = (b["seg"] == seg) & test_mask
        Xa, ya = a["X"][ma], a[key][ma]
        Xb, yb = b["X"][mb], b[key][mb]
        print("\n== %s 注册 %d / 查询 %d ==" % (name, len(Xa), len(Xb)))
        model, secs = pt.train_proto(Xa, ya, args, device)
        Za = cn.embedding(model, Xa, device)
        Zb = cn.embedding(model, Xb, device)
        P, ids = pt.proto_scores(Za, ya)

        acc, n = rank1(frame_keys(b)[mb], Zb, yb, P, ids)
        s, pred, lab, S = frame_eval(Zb, yb, frame_keys(b)[mb], P, ids)
        gen = np.array([S[k, ids.index(l)] for k, l in enumerate(lab)])
        mask = np.ones_like(S, bool)
        for k, l in enumerate(lab):
            mask[k, ids.index(l)] = False
        imp = S[mask]
        auc, eer = cn.auc_eer(gen, imp)
        print("   帧级 rank-1 %.3f（%d 次×%d 类）  AUC %.4f EER %.4f 同源中位 %.3f"
              % (acc, n, len(ids), auc, eer, float(np.median(gen))))
        result["groups"][name] = {"train_blocks": int(len(Xa)), "test_blocks": int(len(Xb)),
                                  "train_seconds": secs, "rank1": acc, "trials": n,
                                  "auc": auc, "eer": eer,
                                  "genuine_med": float(np.median(gen)),
                                  "impostor_med": float(np.median(imp))}

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
