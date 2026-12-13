# -*- coding: utf-8 -*-
"""步 2：不训练基线（多帧平均 + 余弦最近质心）。

协议：注册会话 A → 查询会话 B；同时给同会话参考。
输出：CNN/runs/jumper_puf/baseline.json
"""

from __future__ import annotations

import json
import os

import numpy as np

import dataset as D

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")

GROUPS = [
    ("S2 (2 m UPC, 8 类)", "S2", list(range(1, 9))),
    ("OUT 2 m APC (4 类)", "OUT", [5, 6, 7, 8]),
    ("OUT 1 m APC (4 类)", "OUT", [1, 2, 3, 4]),
]


def rank1(bundle, seg, ids, k, trials, enroll_sess, query_sess, seed=0):
    pools = {i: bundle.select(seg, enroll_sess, i) for i in ids}
    qpools = {i: bundle.select(seg, query_sess, i) for i in ids}
    n = min(min(len(v) for v in pools.values()), min(len(v) for v in qpools.values()))
    trials = int(min(trials, n // k))
    if trials < 1:
        return None

    protos = {i: D.chunk_prototypes(bundle, pools[i], k, trials, seed=seed + i) for i in ids}
    queries = {i: D.chunk_prototypes(bundle, qpools[i], k, trials, seed=seed + 100 + i) for i in ids}

    accs, gen, imp = [], [], []
    for t in range(trials):
        P = np.stack([protos[i][t] for i in ids])
        Q = np.stack([queries[i][t] for i in ids])
        S = Q @ P.T
        accs.append(float((S.argmax(1) == np.arange(len(ids))).mean()))
        gen.extend(np.diag(S).tolist())
        mask = ~np.eye(len(ids), dtype=bool)
        imp.extend(S[mask].tolist())
    auc, eer = D.auc_eer(gen, imp)
    return {
        "k": k, "trials": trials, "rank1_mean": float(np.mean(accs)),
        "rank1_std": float(np.std(accs)), "chance": 1.0 / len(ids),
        "auc": auc, "eer": eer,
        "genuine_med": float(np.median(gen)), "impostor_med": float(np.median(imp)),
    }


def main():
    os.makedirs(OUT, exist_ok=True)
    b = D.load()
    print("样本 %d 条：S2 %d / OUT %d" % (len(b.X), (b.seg == "S2").sum(), (b.seg == "OUT").sum()))
    result = {"n_samples": int(len(b.X)), "groups": {}}
    for name, seg, ids in GROUPS:
        rows = []
        for k in (1, 2, 4, 8, 32, 64):
            r = rank1(b, seg, ids, k, 40, 0, 1, seed=k)
            if r is None:
                continue
            rows.append(r)
            print("  %-22s k=%-3d trials=%-2d rank1=%.3f±%.3f  同/异中位 %.3f/%.3f  AUC=%.3f"
                  % (name, r["k"], r["trials"], r["rank1_mean"], r["rank1_std"],
                     r["genuine_med"], r["impostor_med"], r["auc"]))
        same = rank1(b, seg, ids, 32, 40, 0, 0, seed=7)
        if same:
            print("  %-22s 同会话参考 k=32 rank1=%.3f±%.3f"
                  % (name, same["rank1_mean"], same["rank1_std"]))
        result["groups"][name] = {"cross_session": rows, "same_session_k32": same}

    with open(os.path.join(OUT, "baseline.json"), "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", os.path.join(OUT, "baseline.json"))


if __name__ == "__main__":
    main()
