# -*- coding: utf-8 -*-
"""对照实验：12-01 单独 vs 12-01+11-18；11-19（重插）验证；12-04 测试。

协议（身份 = out_ch，8 类）：
  A 现状：12-01 轮 1-2（与 puf_apc_v1 同配方）
  B 方案：12-01 轮 1-2 + 11-18 全部轮
  C 上界：12-01 全部轮 + 11-18 全部轮
阈值：各条件在 11-19 的真实类自分数第 5 百分位（FNIR=5%）；
评估：11-19（重插验证）、12-04（跨天测试），逐帧取窗余弦中位数。
输出：CNN/runs/jumper_puf/apc_replug_compare_20261206.json
"""

from __future__ import annotations

import json
import os

import numpy as np
import torch

import cnn_denoise as cn
import proto_train as pt

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
CAP = os.path.join(PROJECT, "devices", "yinxun2", "capture")
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
RESULT = os.path.join(OUT, "apc_replug_compare_20261206.json")

PATHS = {
    "12-01": os.path.join(CAP, "jumper_windows_C01_08_L01_08_roll4_20261201"),
    "11-18": os.path.join(CAP, "jumper_windows_C01U_C08U_20261118"),
    "11-19": os.path.join(CAP, "jumper_windows_C01U_C08U_rep_20261119"),
    "12-04": os.path.join(CAP, "jumper_windows_C01_08_L01_08_1r_20261204"),
}


def load_out(path):
    d = cn.load(os.path.abspath(path), 2048)
    m = d["seg"] == "OUT"
    return {k: d[k][m] for k in ("X", "round", "in_ch", "out_ch", "frame", "window")}


def concat(parts):
    return {k: np.concatenate([p[k] for p in parts]) for k in parts[0]}


def evaluate(model, proto, ids, d, device):
    Z = cn.embedding(model, d["X"].astype(np.float32), device)
    keys = np.stack([d["round"], d["in_ch"], d["out_ch"], d["frame"]], axis=1)
    uk, inv = np.unique(keys, axis=0, return_inverse=True)
    S = np.stack([np.median(Z[inv == g] @ proto.T, axis=0) for g in range(len(uk))])
    y = uk[:, 2].astype(int)
    pos = np.array([int(np.where(ids == v)[0][0]) for v in y])
    correct = ids[S.argmax(1)] == y
    gen = S[np.arange(len(y)), pos]
    imp = S.copy()
    imp[np.arange(len(y)), pos] = -2
    imp = imp.max(1)
    auc, eer = cn.auc_eer(gen, imp)
    return {
        "frames": int(len(y)),
        "rank1": float(correct.mean()),
        "auc": float(auc),
        "eer": float(eer),
        "genuine_med": float(np.median(gen)),
        "impostor_med": float(np.median(imp)),
        "genuine_p5": float(np.percentile(gen, 5)),
        "max_score_med": float(np.median(S.max(1))),
        "_gen": gen,
        "_max": S.max(1),
        "_correct": correct,
    }


def with_theta(r, theta):
    acc = r["_max"] >= theta
    out = {k: v for k, v in r.items() if not k.startswith("_")}
    out.update({
        "accept_rate": float(acc.mean()),
        "id_acc_accepted": float(r["_correct"][acc].mean()) if acc.any() else None,
        "id_acc_all": float(r["_correct"].mean()),
    })
    return out


def main():
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    device = torch.device("cpu")
    data = {k: load_out(v) for k, v in PATHS.items()}
    for k, d in data.items():
        print("%-6s OUT 窗 %d，每类 %d" % (k, len(d["X"]), len(d["X"]) // 8))

    a12 = data["12-01"]["round"] <= 2
    conditions = {
        "A_1201_r12": concat([{k: v[a12] for k, v in data["12-01"].items()}]),
        "B_1201_r12_1118": concat([{k: v[a12] for k, v in data["12-01"].items()}, data["11-18"]]),
        "C_1201_all_1118": concat([data["12-01"], data["11-18"]]),
    }

    args = type("Args", (), {})()
    args.dim, args.scale, args.support = 64, 16.0, 32
    args.epochs, args.batch, args.lr = 40, 256, 1e-3

    result = {"protocol": "train 12-01(+11-18), theta@11-19 p5, test 11-19/12-04",
              "conditions": {}}
    for name, tr in conditions.items():
        print("\n== %s：训练窗 %d ==" % (name, len(tr["X"])))
        model, secs = pt.train_proto(tr["X"].astype(np.float32), tr["out_ch"].astype(np.int64),
                                     args, device)
        Z = cn.embedding(model, tr["X"].astype(np.float32), device)
        proto, ids = pt.proto_scores(Z, tr["out_ch"].astype(np.int64))
        ids = np.asarray(ids, dtype=np.int64)
        val = evaluate(model, proto, ids, data["11-19"], device)
        theta = float(np.percentile(val["_gen"], 5))
        print("  theta=%.4f（11-19 自分数 p5）  训练 %.1f s" % (theta, secs))
        entry = {"train_windows": int(len(tr["X"])), "train_seconds": secs,
                 "theta": theta, "ids": [int(i) for i in ids], "eval": {}}
        for split in ("11-18", "11-19", "12-04"):
            r = evaluate(model, proto, ids, data[split], device)
            r = with_theta(r, theta)
            entry["eval"][split] = r
            print("  %-6s 帧 %4d  rank1 %.3f  AUC %.3f  EER %.3f  接受 %.3f  接受后ID %.3f"
                  % (split, r["frames"], r["rank1"], r["auc"], r["eer"],
                     r["accept_rate"], r["id_acc_accepted"] if r["id_acc_accepted"] is not None else -1))
        result["conditions"][name] = entry

    with open(RESULT, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", RESULT)


if __name__ == "__main__":
    main()
