# -*- coding: utf-8 -*-
"""跨会话验证：重插后的第 2 会话作为留出会话。

数据：
  A = jumper_windows_C01U_C08U_20261118（重插前）
  B = jumper_windows_C01U_C08U_rep_（重插后）
协议：
  P1 注册 A 轮1~2 → 查询 B 轮1~2（跨会话 + 重插）
  P2 注册 A 全部     → 查询 B 全部
  P3 训练 A 轮1~2 + B 轮1~2 → 查询 B 轮3~4（训练跨会话、测试留出时段）
每个协议同时给出"纯余弦"参照，用来看数据本身的可达上限。

用法：
    python xsession.py --session-b <B 目录名>
输出：CNN/runs/jumper_puf/xsession.json
"""

from __future__ import annotations

import argparse
import json
import os

import numpy as np
import torch

import dataset as D
import finetune as F
import train_edcnn as T

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")
CAP = os.path.join(D.PROJECT, "devices", "yinxun2", "capture")
A_DIR = os.path.join(CAP, "jumper_windows_C01U_C08U_20261118")
IDS = list(range(1, 9))
KS = (1, 2, 4, 8, 32)


def load_out(root):
    b = D.load(root=root)
    m = np.flatnonzero(b.seg == "OUT")
    return b.X[m], b.ident[m], b.round[m]


def build(parts):
    """parts: [(X, ident, round, is_train)] → Bundle（session 0=训练，1=查询）。"""
    X, ident, rnd, sess = [], [], [], []
    for x, i, r, is_train in parts:
        X.append(x)
        ident.append(i)
        rnd.append(r)
        sess.append(np.zeros(len(x), dtype=np.int64) if is_train
                    else np.ones(len(x), dtype=np.int64))
    return D.Bundle(X=np.concatenate(X), seg=np.array(["OUT"] * sum(len(x) for x in X)),
                    session=np.concatenate(sess), ident=np.concatenate(ident),
                    window=np.zeros(sum(len(x) for x in X), dtype=np.int64),
                    round=np.concatenate(rnd),
                    frame=np.zeros(sum(len(x) for x in X), dtype=np.int64))


def raw_rank1(b, ids=IDS):
    rows = {}
    for k in KS:
        P = {i: D.chunk_prototypes(b, b.select("OUT", 0, i), k, 8, seed=7 + i) for i in ids}
        Q = {i: D.chunk_prototypes(b, b.select("OUT", 1, i), k, 8, seed=77 + i) for i in ids}
        n = min(len(v) for v in P.values())
        hit = tot = 0
        for t in range(n):
            Pm = np.stack([P[i][t] for i in ids])
            Qm = np.stack([Q[i][t] for i in ids])
            hit += int((Qm @ Pm.T).argmax(1).__eq__(np.arange(len(ids))).sum())
            tot += len(ids)
        rows[k] = hit / tot
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--session-b", required=True, help="重插后会话的窗口目录名（devices/yinxun2/capture/ 下）")
    ap.add_argument("--steps", type=int, default=1200)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    torch.set_num_threads(max(1, os.cpu_count() // 2))
    Xa, ia, ra = load_out(A_DIR)
    Xb, ib, rb = load_out(os.path.join(CAP, args.session_b))
    print("A %d 窗（%s），B %d 窗（%s）" % (len(Xa), os.path.basename(A_DIR),
                                          len(Xb), args.session_b))

    protocols = {
        "P1 注册A(1~2)→查询B(1~2)": (
            [(Xa[ra <= 2], ia[ra <= 2], ra[ra <= 2], True)],
            [(Xb[rb <= 2], ib[rb <= 2], rb[rb <= 2], False)]),
        "P2 注册A全部→查询B全部": (
            [(Xa, ia, ra, True)], [(Xb, ib, rb, False)]),
        "P3 训练A(1~2)+B(1~2)→查询B(3~4)": (
            [(Xa, ia, ra, True), (Xb[rb <= 2], ib[rb <= 2], rb[rb <= 2], True)],
            [(Xb[rb > 2], ib[rb > 2], rb[rb > 2], False)]),
    }

    result = {}
    for name, (train_parts, query_parts) in protocols.items():
        b = build(train_parts + query_parts)
        ref = raw_rank1(b)
        model = F.finetune(b, IDS, args.steps, 6, seed=11, lr=args.lr,
                           init_path=F.INIT, aug="light", pool=8, backbone="base",
                           device=args.device)
        rows = T.evaluate(model, b, "OUT", IDS, ks=KS)
        result[name] = {"py_cosine": ref,
                        "edcnn": {r["k"]: r["rank1"] for r in rows}}
        print("%-28s 余弦 " % name + " ".join("k=%d %.3f" % (k, v) for k, v in ref.items()))
        print("%-28s 网络 " % "" + " ".join("k=%d %.3f" % (r["k"], r["rank1"]) for r in rows))

    path = os.path.join(OUT, "xsession.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("写出", path)


if __name__ == "__main__":
    main()
