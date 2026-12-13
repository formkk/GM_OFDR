# -*- coding: utf-8 -*-
"""质量门控 + 稳健聚合对照（同一模型，5 个打分变体）。

变体：
  V0 块级，全量
  V1 块级，显著度 p1 门控
  V2 帧级，4 块中位数（全量）
  V3 帧级中位数 + p1 门控
  V4 帧级中位数 + p5 门控

训练：12-01 APC；测试：12-04 APC；未知：12-04 UPC（仅负载线 L 有意义）。
输出：CNN/runs/jumper_puf/proto_robust_20261205.json
"""

from __future__ import annotations

import argparse
import csv
import json
import os

import numpy as np
import torch

import cnn_denoise as cn
import proto_train as pt

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")


def load_with_prom(root, npts):
    """与 cnn_denoise.load 相同排序，额外返回 prominence 与帧分组键。"""
    by_file = {}
    with open(os.path.join(root, "segments.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["valid"] != "1":
                continue
            by_file.setdefault(r["vector_file"], []).append(r)
    rows = []
    for rel, items in by_file.items():
        arr = np.fromfile(os.path.join(root, rel), dtype="<f4").reshape(-1, npts)
        for r in items:
            rows.append((int(r["round"]), int(r["in_ch"]), int(r["out_ch"]),
                         r["seg_type"], int(r["frame"]), int(r["window"]),
                         float(r["prominence_db"]) if r["prominence_db"] else float("nan"),
                         arr[int(r["vector_index"])]))
    rows.sort(key=lambda t: (t[0], t[1], t[2], t[3], t[5], t[4]))
    keys = np.array([(t[0], t[1], t[2], t[4]) for t in rows])
    return {
        "X": np.stack([t[7] for t in rows]).astype(np.float32),
        "round": np.array([t[0] for t in rows], np.int64),
        "in_ch": np.array([t[1] for t in rows], np.int64),
        "out_ch": np.array([t[2] for t in rows], np.int64),
        "seg": np.array([t[3] for t in rows]),
        "frame": np.array([t[4] for t in rows], np.int64),
        "prom": np.array([t[6] for t in rows], np.float64),
        "frame_key": keys,
    }


def frame_group(keys):
    _, inv = np.unique(keys, axis=0, return_inverse=True)
    return inv


def agg(values, groups, how):
    if how == "block":
        return values, np.arange(len(values))
    out = np.array([np.median(values[groups == g]) for g in np.unique(groups)])
    return out, np.unique(groups)


def eval_variant(Z_known, y_known, g_known, Z_unk, g_unk, P, ids, keep_known, keep_unk, how):
    def score(Z):
        return (Z @ P.T)

    Sk = score(Z_known)
    Su = score(Z_unk)
    mk = keep_known
    mu = keep_unk

    if how == "block":
        kn = Sk[mk].max(1)
        un = Su[mu].max(1)
        pred_u = Su[mu].argmax(1) if mu.any() else np.array([], dtype=np.int64)
        # 闭集 rank-1：块级
        pred = Sk[mk].argmax(1)
        acc = float((np.array(ids)[pred] == y_known[mk]).mean()) if mk.any() else float("nan")
    else:
        gk = frame_group(g_known[mk])
        gu = frame_group(g_unk[mu]) if mu.any() else np.array([])
        sk = Sk[mk]
        su = Su[mu]
        # 每帧、每类：块中位数
        rows = []
        for g in np.unique(gk):
            rows.append(np.median(sk[gk == g], axis=0))
        M = np.stack(rows) if rows else np.zeros((0, len(ids)))
        kn = M.max(1)
        pred = M.argmax(1)
        # 帧标签：取该帧块的多数标签
        lab = np.array([np.bincount(y_known[mk][gk == g] - 1).argmax() + 1 for g in np.unique(gk)])
        acc = float((np.array(ids)[pred] == lab).mean()) if len(lab) else float("nan")
        rows_u = []
        su_m = su if len(su) else np.zeros((0, len(ids)))
        for g in np.unique(gu):
            rows_u.append(np.median(su_m[gu == g], axis=0))
        U = np.stack(rows_u) if rows_u else np.zeros((0, len(ids)))
        un = U.max(1) if len(U) else np.zeros(0)
        pred_u = U.argmax(1) if len(U) else np.array([], dtype=np.int64)

    auc, eer = cn.auc_eer(kn, un)
    res = {"n_known": int(len(kn)), "n_unknown": int(len(un)), "auc": auc, "eer": eer,
           "known_med": float(np.median(kn)), "known_p1": float(np.percentile(kn, 1)),
           "known_p10": float(np.percentile(kn, 10)),
           "unknown_med": float(np.median(un)) if len(un) else float("nan"),
           "unknown_p90": float(np.percentile(un, 90)) if len(un) else float("nan"),
           "closed_rank1": acc}
    for q in (1, 5):
        t = float(np.percentile(kn, q))
        res["fmr_at_fnir_%d" % q] = float(np.mean(un >= t)) if len(un) else float("nan")
    res["unknown_to_id"] = {str(ids[j]): int((pred_u == j).sum()) for j in range(len(ids))} \
        if len(pred_u) else {}
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--train", required=True)
    ap.add_argument("--test", required=True)
    ap.add_argument("--unknown", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "proto_robust_20261205.json"))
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
    tr = load_with_prom(os.path.abspath(args.train), args.points)
    te = load_with_prom(os.path.abspath(args.test), args.points)
    un = load_with_prom(os.path.abspath(args.unknown), args.points)

    result = {"train": os.path.abspath(args.train), "test": os.path.abspath(args.test),
              "unknown": os.path.abspath(args.unknown), "epochs": args.epochs,
              "variants": ["V0 block/all", "V1 block/p1", "V2 frame/all",
                           "V3 frame/p1", "V4 frame/p5"], "groups": {}}

    for name, key, seg in (("C 连接线", "in_ch", "S2"), ("L 负载线", "out_ch", "OUT")):
        mtr = tr["seg"] == seg
        mte = te["seg"] == seg
        mun = un["seg"] == seg
        Xtr, ytr = tr["X"][mtr], tr[key][mtr]
        print("\n== %s 训练 %d ==" % (name, len(Xtr)))
        model, secs = pt.train_proto(Xtr, ytr, args, device)
        Ztr = cn.embedding(model, Xtr, device)
        Zte = cn.embedding(model, te["X"][mte], device)
        Zu = cn.embedding(model, un["X"][mun], device)
        P, ids = pt.proto_scores(Ztr, ytr)

        prom = tr["prom"][mtr]
        p1 = float(np.percentile(prom, 1))
        p5 = float(np.percentile(prom, 5))
        keep_tr = prom >= p1
        # 用训练集门控阈值应用到测试/未知
        keep_te = te["prom"][mte] >= p1
        keep_un = un["prom"][mun] >= p1
        keep_te5 = te["prom"][mte] >= p5
        keep_un5 = un["prom"][mun] >= p5

        variants = {
            "V0 block/all": (Zte, np.ones(len(keep_te), bool), Zu, np.ones(len(keep_un), bool), "block"),
            "V1 block/p1": (Zte, keep_te, Zu, keep_un, "block"),
            "V2 frame/all": (Zte, np.ones(len(keep_te), bool), Zu, np.ones(len(keep_un), bool), "frame"),
            "V3 frame/p1": (Zte, keep_te, Zu, keep_un, "frame"),
            "V4 frame/p5": (Zte, keep_te5, Zu, keep_un5, "frame"),
        }
        result["groups"][name] = {"train_seconds": secs, "p1": p1, "p5": p5, "variants": {}}
        for vname, (Zk, kk, Zu_, ku, how) in variants.items():
            r = eval_variant(Zk, te[key][mte], te["frame_key"][mte], Zu_,
                             un["frame_key"][mun], P, ids, kk, ku, how)
            r["gated_out"] = float(1 - kk.mean())
            result["groups"][name]["variants"][vname] = r
            print("   %-12s 闭集 %.3f  AUC %.4f EER %.4f FMR@1%% %.3f（剔除 %.2f%%）"
                  % (vname, r["closed_rank1"], r["auc"], r["eer"],
                     r["fmr_at_fnir_1"], 100 * r["gated_out"]))

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
