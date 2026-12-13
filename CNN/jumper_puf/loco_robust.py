# -*- coding: utf-8 -*-
"""同类型未知（留一类）+ 新打分口径（原型 + 帧内中位数）。

每折：7 类训练（轮 1-2），留出类当未知；测试轮 3-4。
仅评估负载线 L（产品目标）；C 组若需可改 --group。
输出：CNN/runs/jumper_puf/loco_robust_20261205.json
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


def fkeys(d, mask):
    return np.stack([d["round"][mask], d["in_ch"][mask], d["out_ch"][mask],
                     d["frame"][mask]], axis=1)


def frame_scores(Z, keys, P):
    """每帧对每个原型取 4 块中位数 → (帧数, 类数)。"""
    _, inv = np.unique(keys, axis=0, return_inverse=True)
    rows = []
    for g in np.unique(inv):
        rows.append(np.median(Z[inv == g] @ P.T, axis=0))
    return np.stack(rows), np.unique(inv)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "loco_robust_20261205.json"))
    ap.add_argument("--group", default="OUT", choices=["OUT", "S2"])
    ap.add_argument("--split", default="rounds", choices=["rounds", "routes"],
                    help="rounds：轮1-2训练/轮3-4测试；routes：IN1-4训练/IN5-8测试（单轮数据用）")
    ap.add_argument("--folds", default="1-8")
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--scale", type=float, default=16.0)
    ap.add_argument("--support", type=int, default=32)
    ap.add_argument("--device", default="cpu")
    args = ap.parse_args()

    folds = []
    for part in args.folds.split(","):
        if "-" in part:
            a, b = part.split("-")
            folds.extend(range(int(a), int(b) + 1))
        else:
            folds.append(int(part))

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    d = cn.load(os.path.abspath(args.data), args.points)
    seg = d["seg"] == args.group
    ident = d["in_ch"] if args.group == "S2" else d["out_ch"]

    results = []
    dist_total = {}
    for h in folds:
        if args.split == "rounds":
            enroll = np.isin(d["round"], [1, 2])
        else:
            enroll = d["in_ch"] <= 4
        tr = seg & enroll & (ident != h)
        tk = seg & (~enroll) & (ident != h)
        tu = seg & (~enroll) & (ident == h)
        ids = sorted(set(int(x) for x in np.unique(ident)) - {h})
        remap = {i: k for k, i in enumerate(ids)}
        ytr = np.array([remap[int(i)] for i in ident[tr]], dtype=np.int64)

        model, secs = pt.train_proto(d["X"][tr], ytr, args, device)
        Ztr = cn.embedding(model, d["X"][tr], device)
        Zk = cn.embedding(model, d["X"][tk], device)
        Zu = cn.embedding(model, d["X"][tu], device)
        P, _ = pt.proto_scores(Ztr, np.array([ids[remap[int(i)]] for i in ident[tr]]))

        Sk, _ = frame_scores(Zk, fkeys(d, tk), P)
        Su, _ = frame_scores(Zu, fkeys(d, tu), P)
        # 帧标签
        _, invk = np.unique(fkeys(d, tk), axis=0, return_inverse=True)
        lab = []
        for g in np.unique(invk):
            lab.append(int(np.bincount([remap[int(v)] for v in ident[tk][invk == g]]).argmax()))
        lab = np.array(lab)

        kn = Sk.max(1)
        un = Su.max(1)
        auc, eer = cn.auc_eer(kn, un)
        r1 = float((np.array(ids)[Sk.argmax(1)] == np.array([ids[l] for l in lab])).mean())
        fr = {"fold": h, "rank1": r1, "auc": auc, "eer": eer,
              "known_med": float(np.median(kn)), "unknown_med": float(np.median(un)),
              "train_seconds": secs}
        for q in (1, 5):
            t = float(np.percentile(kn, q))
            fr["fmr_at_fnir_%d" % q] = float(np.mean(un >= t))
        arg = Su.argmax(1)
        for j in range(len(ids)):
            dist_total[str(ids[j])] = dist_total.get(str(ids[j]), 0) + int((arg == j).sum())
        results.append(fr)
        print("fold %d  rank1 %.3f AUC %.4f EER %.4f FMR@1%% %.3f"
              % (h, r1, auc, eer, fr["fmr_at_fnir_1"]))

    keys = ("rank1", "auc", "eer", "fmr_at_fnir_1", "fmr_at_fnir_5", "known_med", "unknown_med")
    summary = {k: {"mean": float(np.mean([r[k] for r in results])),
                   "std": float(np.std([r[k] for r in results]))} for k in keys}
    print("\n汇总 rank1 %.3f±%.3f  AUC %.4f±%.4f  EER %.4f±%.4f  FMR@1%% %.3f±%.3f"
          % (summary["rank1"]["mean"], summary["rank1"]["std"],
             summary["auc"]["mean"], summary["auc"]["std"],
             summary["eer"]["mean"], summary["eer"]["std"],
             summary["fmr_at_fnir_1"]["mean"], summary["fmr_at_fnir_1"]["std"]))

    out = {"data": os.path.abspath(args.data), "group": args.group,
           "folds": folds, "epochs": args.epochs, "summary": summary,
           "unknown_to_id": dist_total, "runs": results}
    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)
    print("写出", args.out)


if __name__ == "__main__":
    main()
