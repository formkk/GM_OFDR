# -*- coding: utf-8 -*-
"""阶段 1 离线回放 MVP：原始窗口 → 三态结果。

流程：
  训练 12-01 轮 1-2（原型）→ 注册表（身份=端口）
  阈值：12-01 轮 3-4 的自分数第 5 百分位（FNIR=5%）
  回放：任意窗口数据集，逐帧（4 块中位数）输出 正常 / 与 x 口错接 / 未注册
输出：JSON 汇总 + CSV 逐帧；权重存 weights/<run>/model.pt + manifest.json
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import time

import numpy as np
import torch

import cnn_denoise as cn
import proto_train as pt

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")


def keys(d, mask):
    return np.stack([d["round"][mask], d["in_ch"][mask], d["out_ch"][mask],
                     d["frame"][mask]], axis=1)


def frame_medians(Z, k, P):
    uk, inv = np.unique(k, axis=0, return_inverse=True)
    rows = [np.median(Z[inv == gi] @ P.T, axis=0) for gi in range(len(uk))]
    return np.stack(rows), uk, inv


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--train", required=True)
    ap.add_argument("--replay", action="append", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "mvp_replay.json"))
    ap.add_argument("--weights-dir", default=os.path.join(OUT, "weights"))
    ap.add_argument("--fnir", type=float, default=0.05)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--scale", type=float, default=16.0)
    ap.add_argument("--support", type=int, default=32)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--device", default="cpu")
    args = ap.parse_args()

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    train = cn.load(os.path.abspath(args.train), args.points)
    seg = train["seg"] == "OUT"
    enroll = np.isin(train["round"], [1, 2])
    calib = np.isin(train["round"], [3, 4])

    tr = seg & enroll
    ya = train["out_ch"][tr]
    print("训练 %d 块；标定 %d 帧" % (int(tr.sum()), int((seg & calib).sum())))
    model, secs = pt.train_proto(train["X"][tr], ya, args, device)
    Za = cn.embedding(model, train["X"][tr], device)
    P, ids = pt.proto_scores(Za, ya)

    # 阈值：标定轮自分数 percentile(fnir)
    mc = seg & calib
    Zc = cn.embedding(model, train["X"][mc], device)
    Sc, uk, inv = frame_medians(Zc, keys(train, mc), P)
    lab = np.array([ids.index(int(np.bincount(train["out_ch"][mc][inv == gi] - 1).argmax() + 1))
                    for gi in range(len(uk))])
    self_score = Sc[np.arange(len(Sc)), lab]
    theta = float(np.percentile(self_score, args.fnir * 100))
    print("阈值 theta=%.4f（自分数 p%d）" % (theta, int(args.fnir * 100)))

    run_dir = os.path.join(args.weights_dir, "mvp_apc1201_%s" % time.strftime("%Y%m%d"))
    os.makedirs(run_dir, exist_ok=True)
    torch.save(model.state_dict(), os.path.join(run_dir, "model.pt"))
    manifest = {"train": os.path.abspath(args.train), "epochs": args.epochs, "dim": args.dim,
                "scale": args.scale, "support": args.support, "fnir": args.fnir,
                "theta": theta, "ids": ids, "input_points": args.points,
                "train_seconds": secs, "created": time.strftime("%Y-%m-%dT%H:%M:%S")}
    with open(os.path.join(run_dir, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)

    home = {int(i): int(i) for i in ids}   # MVP：注册时身份=端口
    rows_all, summary = [], []
    for rp in args.replay:
        d = cn.load(os.path.abspath(rp), args.points)
        m = d["seg"] == "OUT"
        Z = cn.embedding(model, d["X"][m], device)
        S, uk, inv = frame_medians(Z, keys(d, m), P)
        best = np.array(ids)[S.argmax(1)]
        score = S.max(1)
        ports = uk[:, 2]
        counts = {"normal": 0, "swapped": 0, "unregistered": 0}
        correct = 0
        for gi in range(len(uk)):
            b, s, p = int(best[gi]), float(score[gi]), int(ports[gi])
            if s < theta:
                st = "unregistered"
            elif home.get(b, -1) != p:
                st = "swapped"
            else:
                st = "normal"
            counts[st] += 1
            correct += int(b == p)
            rows_all.append({"dataset": os.path.basename(os.path.abspath(rp)),
                             "round": int(uk[gi, 0]), "in_ch": int(uk[gi, 1]),
                             "out_ch": p, "frame": int(uk[gi, 3]),
                             "best_id": b, "score": round(s, 4), "state": st,
                             "home_port": home.get(b, -1)})
        n = len(best)
        summary.append({"dataset": os.path.abspath(rp), "frames": n,
                        "normal": counts["normal"], "swapped": counts["swapped"],
                        "unregistered": counts["unregistered"],
                        "accepted_rate": (counts["normal"] + counts["swapped"]) / max(1, n),
                        "rank1_id_matches_port": correct / max(1, n)})
        print("%-60s 帧 %d 正常 %d 错接 %d 未注册 %d（接受 %.1f%%，ID=端口 %.3f）"
              % (os.path.basename(rp.rstrip("\\/")), n, counts["normal"], counts["swapped"],
                 counts["unregistered"], 100 * (counts["normal"] + counts["swapped"]) / max(1, n),
                 correct / max(1, n)))

    base = os.path.splitext(os.path.abspath(args.out))[0]
    with open(base + ".json", "w", encoding="utf-8") as f:
        json.dump({"theta": theta, "fnir_target": args.fnir, "weights": run_dir,
                   "train_seconds": secs, "replay": summary}, f, ensure_ascii=False, indent=2)
    with open(base + "_frames.csv", "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["dataset", "round", "in_ch", "out_ch", "frame",
                                          "best_id", "score", "state", "home_port"])
        w.writeheader()
        for r in rows_all:
            w.writerow({k: r[k] for k in w.fieldnames})
    print("写出", base + ".json", "与", base + "_frames.csv")


if __name__ == "__main__":
    main()
