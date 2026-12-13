# -*- coding: utf-8 -*-
"""会话内不训练基线：多块平均 + 余弦最近质心（8 类身份，连接 C / 负载 L 分开）。

划分：轮次 1-2 注册，轮次 3-4 查询（同一会话，不跨会话）。
打分：±2 点平移在此脚本不启用（窗口已在提取阶段对齐），用零均值单位向量的点积。
输出：CNN/runs/jumper_puf/baseline_sessionA_b<块长>.json
"""

from __future__ import annotations

import argparse
import csv
import json
import os

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")

KS = (1, 2, 4, 8, 16, 32)


def auc_eer(genuine, impostor):
    g = np.asarray(genuine, dtype=np.float64)
    i = np.asarray(impostor, dtype=np.float64)
    if len(g) == 0 or len(i) == 0:
        return float("nan"), float("nan")
    scores = np.concatenate([g, i])
    labels = np.concatenate([np.ones(len(g)), np.zeros(len(i))])
    order = np.argsort(scores, kind="mergesort")
    ranks = np.empty(len(scores), dtype=np.float64)
    ranks[order] = np.arange(1, len(scores) + 1)
    n1, n0 = len(g), len(i)
    auc = (ranks[labels == 1].sum() - n1 * (n1 + 1) / 2.0) / (n1 * n0)
    order = np.argsort(-scores, kind="mergesort")
    lab = labels[order]
    tpr = np.cumsum(lab) / n1
    fpr = np.cumsum(1 - lab) / n0
    # EER 在 FNR = FPR（即 tpr + fpr = 1）处取；用首次跨过插值近似
    gap = tpr + fpr - 1.0
    idx = int(np.argmax(gap >= 0.0))
    if idx > 0 and gap[idx] != gap[idx - 1]:
        w = gap[idx - 1] / (gap[idx - 1] - gap[idx])
        f = fpr[idx - 1] + w * (fpr[idx] - fpr[idx - 1])
        return float(auc), float(f)
    return float(auc), float(fpr[idx])


def normalize_rows(X):
    X = np.asarray(X, dtype=np.float64)
    X = X - X.mean(1, keepdims=True)
    n = np.linalg.norm(X, axis=1, keepdims=True)
    n[n == 0] = 1.0
    return X / n


def load(root, npts):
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
                         int(r["frame"]), r["seg_type"], int(r["window"]),
                         arr[int(r["vector_index"])]))
    rows.sort(key=lambda t: (t[0], t[1], t[2], t[4], t[5], t[3]))
    return {
        "X": normalize_rows(np.stack([t[6] for t in rows])),
        "round": np.array([t[0] for t in rows], dtype=np.int64),
        "in_ch": np.array([t[1] for t in rows], dtype=np.int64),
        "out_ch": np.array([t[2] for t in rows], dtype=np.int64),
        "seg": np.array([t[4] for t in rows]),
        "window": np.array([t[5] for t in rows], dtype=np.int64),
    }


def pair_stats(Z, ident, n_pairs, seed):
    rng = np.random.default_rng(seed)
    ids = np.unique(ident)
    by = {i: np.flatnonzero(ident == i) for i in ids}
    gen = []
    per_id = max(1, n_pairs // len(ids))
    for i in ids:
        idx = by[i]
        if len(idx) < 2:
            continue
        a = rng.integers(0, len(idx), per_id)
        b = rng.integers(0, len(idx), per_id)
        keep = a != b
        gen.extend((Z[idx[a[keep]]] * Z[idx[b[keep]]]).sum(1).tolist())
    imp = []
    per_pair = max(1, n_pairs // max(1, len(ids) * (len(ids) - 1) // 2))
    for x in range(len(ids)):
        for y in range(x + 1, len(ids)):
            a = rng.choice(by[ids[x]], per_pair)
            b = rng.choice(by[ids[y]], per_pair)
            imp.extend((Z[a] * Z[b]).sum(1).tolist())
    return gen, imp


def rank1(Z, ident, enroll, ks, trials, seed):
    ids = np.unique(ident)
    pools = {i: (np.flatnonzero(enroll & (ident == i)),
                 np.flatnonzero((~enroll) & (ident == i))) for i in ids}
    out = []
    for k in ks:
        rng = np.random.default_rng(seed + k)
        max_trials = min(min(len(a), len(b)) // k for a, b in pools.values())
        t_count = int(min(trials, max_trials))
        if t_count < 1:
            continue
        accs, gen, imp = [], [], []
        for _ in range(t_count):
            P = np.stack([Z[rng.choice(pools[i][0], k, replace=False)].mean(0) for i in ids])
            Q = np.stack([Z[rng.choice(pools[i][1], k, replace=False)].mean(0) for i in ids])
            P /= np.linalg.norm(P, axis=1, keepdims=True) + 1e-12
            Q /= np.linalg.norm(Q, axis=1, keepdims=True) + 1e-12
            S = Q @ P.T
            accs.append(float((S.argmax(1) == np.arange(len(ids))).mean()))
            gen.extend(np.diag(S).tolist())
            imp.extend(S[~np.eye(len(ids), dtype=bool)].tolist())
        auc, eer = auc_eer(gen, imp)
        out.append({"k": k, "trials": t_count,
                    "rank1_mean": float(np.mean(accs)), "rank1_std": float(np.std(accs)),
                    "chance": 1.0 / len(ids), "auc": auc, "eer": eer,
                    "genuine_med": float(np.median(gen)),
                    "impostor_med": float(np.median(imp))})
    return out


def route_invariance(Z, ident, other, mask):
    """同身份跨路由（另一通道变化）vs 异身份（另一通道固定）的模板分布对比。"""
    tpl = {}
    for i, o in sorted(set(zip(ident[mask].tolist(), other[mask].tolist()))):
        v = Z[mask & (ident == i) & (other == o)].mean(0)
        tpl[(i, o)] = v / (np.linalg.norm(v) + 1e-12)

    by_id, by_other = {}, {}
    for (i, o), v in tpl.items():
        by_id.setdefault(i, []).append(v)
        by_other.setdefault(o, []).append(v)
    gen = [float(v[x] @ v[y]) for v in by_id.values()
           for x in range(len(v)) for y in range(x + 1, len(v))]
    imp = [float(v[x] @ v[y]) for v in by_other.values()
           for x in range(len(v)) for y in range(x + 1, len(v))]
    auc, eer = auc_eer(gen, imp)
    return {"auc": auc, "eer": eer, "genuine_n": len(gen), "impostor_n": len(imp),
            "genuine_med": float(np.median(gen)), "impostor_med": float(np.median(imp))}


def summarize(name, Z, ident, enroll, other, block_len, seed):
    gen, imp = pair_stats(Z, ident, 20000, seed)
    auc, eer = auc_eer(gen, imp)
    block = {"auc": auc, "eer": eer, "n_genuine": len(gen), "n_impostor": len(imp),
             "genuine_p10": float(np.percentile(gen, 10)),
             "genuine_med": float(np.median(gen)),
             "genuine_p90": float(np.percentile(gen, 90)),
             "impostor_p90": float(np.percentile(imp, 90)),
             "impostor_med": float(np.median(imp))}
    rows = rank1(Z, ident, enroll, KS, 20, seed)
    inv = route_invariance(Z, ident, other, np.ones(len(ident), dtype=bool))
    print("[%s] 块长 %d  单块 同源中位 %.3f（p10 %.3f） 异源中位 %.3f（p90 %.3f） 单块 AUC %.3f"
          % (name, block_len, block["genuine_med"], block["genuine_p10"],
             block["impostor_med"], block["impostor_p90"], block["auc"]))
    for r in rows:
        print("    k=%-2d trials=%-2d rank1=%.3f±%.3f  AUC=%.3f  EER=%.3f"
              % (r["k"], r["trials"], r["rank1_mean"], r["rank1_std"], r["auc"], r["eer"]))
    print("    路由不变性：同身份跨路由中位 %.3f / 异身份同路由中位 %.3f / AUC %.3f"
          % (inv["genuine_med"], inv["impostor_med"], inv["auc"]))
    return {"block_len": block_len, "block_level": block, "rank1": rows, "route_invariance": inv}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--windows", required=True)
    ap.add_argument("--block-points", type=int, required=True)
    ap.add_argument("--tag", default="A")
    ap.add_argument("--enroll-rounds", default="1,2")
    args = ap.parse_args()

    d = load(os.path.abspath(args.windows), args.block_points)
    enroll_rounds = {int(x) for x in args.enroll_rounds.split(",")}
    enroll = np.isin(d["round"], list(enroll_rounds))
    rnd = d["round"]

    result = {"windows": os.path.abspath(args.windows), "block_points": args.block_points,
              "session": args.tag, "enroll_rounds": sorted(enroll_rounds),
              "query_rounds": sorted(set(int(x) for x in np.unique(rnd)) - enroll_rounds),
              "n_blocks": int(len(d["X"])), "groups": {}}

    for name, seg, ident, other in (
            ("C 连接线 (in_ch 1~8)", "S2", d["in_ch"], d["out_ch"]),
            ("L 负载线 (out_ch 1~8)", "OUT", d["out_ch"], d["in_ch"])):
        m = d["seg"] == seg
        print("\n== %s  块数 %d ==" % (name, int(m.sum())))
        result["groups"][name] = summarize(name, d["X"][m], ident[m], enroll[m],
                                          other[m], args.block_points, seed=11)

    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, "baseline_session%s_b%d.json" % (args.tag, args.block_points))
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", path)


if __name__ == "__main__":
    main()
