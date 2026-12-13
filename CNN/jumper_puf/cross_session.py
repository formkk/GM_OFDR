# -*- coding: utf-8 -*-
"""跨会话评估：注册会话 A，查询会话 B（重插/隔天）。

协议（连接线 C 与负载线 L 分别统计）：
  P1 注册 A(轮1~2)          -> 查询 B(轮1~2)
  P2 注册 A(全部)            -> 查询 B(全部)
  P3 训练 A(全部)+B(轮1~2)   -> 查询 B(轮3~4)

每个协议同时给出 1D-CNN 嵌入与原始余弦，口径与 gate1_checks 一致。
输出：CNN/runs/jumper_puf/cross_session.json

用法：
  python cross_session.py --session-a <A目录> --session-b <B目录>
自检（A=B，仅验证脚本链路，不可作为结论）：
  python cross_session.py --session-a <A目录> --session-b <A目录> --epochs 5 --out .../cross_session_selftest.json
"""

from __future__ import annotations

import argparse
import json
import os

import numpy as np
import torch

import cnn_denoise as cn
import gate1_checks as g1

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")

PROTOCOLS = ("P1", "P2", "P3")


def build():
    ap = argparse.ArgumentParser()
    ap.add_argument("--session-a", required=True)
    ap.add_argument("--session-b", required=True)
    ap.add_argument("--out", default=os.path.join(OUT, "cross_session.json"))
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--temp", type=float, default=10.0)
    ap.add_argument("--device", default="cpu")
    ap.add_argument("--protocols", default="P1,P2,P3",
                    help="要运行的协议，逗号分隔；单轮会话只能跑 P2")
    return ap.parse_args()


def protocol_masks(session, rnd):
    a, b = session == 0, session == 1
    p1 = ((a & np.isin(rnd, [1, 2])), (b & np.isin(rnd, [1, 2])))
    p2 = (a, b)
    p3 = ((a | (b & np.isin(rnd, [1, 2]))), (b & np.isin(rnd, [3, 4])))
    return {"P1": p1, "P2": p2, "P3": p3}


def main():
    args = build()
    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    print("device", device, "torch", torch.__version__)

    da = cn.load(os.path.abspath(args.session_a), args.points)
    db = cn.load(os.path.abspath(args.session_b), args.points)
    n_a = len(da["X"])
    X = np.vstack([da["X"], db["X"]]).astype(np.float32)
    in_ch = np.concatenate([da["in_ch"], db["in_ch"]])
    out_ch = np.concatenate([da["out_ch"], db["out_ch"]])
    seg = np.concatenate([da["seg"], db["seg"]])
    rnd = np.concatenate([da["round"], db["round"]])
    session = np.concatenate([np.zeros(n_a, np.int64), np.ones(len(db["X"]), np.int64)])
    print("A %d 块 / B %d 块" % (n_a, len(db["X"])))

    masks = protocol_masks(session, rnd)
    wanted = {x.strip() for x in args.protocols.split(",") if x.strip()}
    result = {"session_a": os.path.abspath(args.session_a),
              "session_b": os.path.abspath(args.session_b),
              "epochs": args.epochs, "dim": args.dim, "protocols": {}}

    for name, (train_base, test_base) in masks.items():
        if name not in wanted:
            continue
        result["protocols"][name] = {}
        for group, seg_name, ident in (("C", "S2", in_ch), ("L", "OUT", out_ch)):
            train_mask = train_base & (seg == seg_name)
            test_mask = test_base & (seg == seg_name)
            if train_mask.sum() < 8 or test_mask.sum() < 8:
                print("\n== %s / %s 跳过：训练 %d / 测试 %d（样本不足） ==" %
                      (name, group, int(train_mask.sum()), int(test_mask.sum())))
                continue
            print("\n== %s / %s 训练 %d / 测试 %d ==" %
                  (name, group, int(train_mask.sum()), int(test_mask.sum())))

            model, secs = g1.train_cnn(X[train_mask], ident[train_mask] - 1, args, device)
            ztr = cn.embedding(model, X[train_mask], device)
            zte = cn.embedding(model, X[test_mask], device)
            cnn = g1.evaluate(ztr, zte, ident[train_mask], ident[test_mask], "CNN 嵌入")

            xn = g1.norm_rows(np.vstack([X[train_mask], X[test_mask]]))
            base = g1.evaluate(xn[:len(ztr)], xn[len(ztr):],
                               ident[train_mask], ident[test_mask], "原始余弦")

            result["protocols"][name][group] = {
                "train_blocks": int(train_mask.sum()), "test_blocks": int(test_mask.sum()),
                "train_seconds": secs, "cnn": cnn, "baseline": base}

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
