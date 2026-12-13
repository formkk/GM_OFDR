# -*- coding: utf-8 -*-
"""多帧滚动平均对照 + 跳线长度核对 ID。

滚动：同一路由连续 N 帧的窗口/嵌入取均值（N=1/2/4/8），再与注册会话原型做余弦。
长度：P7→P8 跨距（span_ref_m）按 out_ch 统计，检查跨会话一致性与最近长度匹配。
输出：CNN/runs/jumper_puf/puf_rolling_length_20261206.json
"""

from __future__ import annotations

import csv
import json
import os
import statistics

import numpy as np
import torch

import cnn_denoise as cn
import proto_train as pt

PROJECT = r"C:\Mycode\GM-OFDR"
CAP = os.path.join(PROJECT, "devices", "yinxun2", "capture")
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
RESULT = os.path.join(OUT, "puf_rolling_length_20261206.json")
MODEL = os.path.join(OUT, "weights", "mvp_apc1201_20261205", "model.pt")

SESSIONS = {
    "12-01": "jumper_windows_C01_08_L01_08_roll4_20261201",
    "11-18": "jumper_windows_C01U_C08U_20261118",
    "11-19": "jumper_windows_C01U_C08U_rep_20261119",
    "12-04": "jumper_windows_C01_08_L01_08_1r_20261204",
}
PAIRS = [("12-01", "12-04"), ("11-18", "11-19"),
         ("12-01", "11-18"), ("11-18", "12-01")]
NS = (1, 2, 4, 8)


def load(session):
    d = cn.load(os.path.join(CAP, SESSIONS[session]), 2048)
    m = d["seg"] == "OUT"
    out = {k: d[k][m] for k in ("X", "round", "in_ch", "out_ch", "frame", "window")}
    out["X"] = out["X"].astype(np.float32)
    return out


def unit(v):
    return v / (np.linalg.norm(v) + 1e-12)


def blocks(d, Z, n):
    """同一 (round,in,out) 连续 n 帧的窗口/嵌入均值；返回块向量、标签、帧数。"""
    groups = {}
    keys = np.stack([d["round"], d["in_ch"], d["out_ch"], d["frame"]], axis=1)
    for row, key in enumerate(keys):
        groups.setdefault(tuple(int(x) for x in key), []).append(row)
    by_route = {}
    for (rnd, ic, oc, fr), rows in groups.items():
        by_route.setdefault((rnd, ic, oc), []).append((fr, rows))
    vecs, labels, counts = [], [], []
    for (rnd, ic, oc), items in sorted(by_route.items()):
        items.sort()
        frames = [f for f, _ in items]
        for s in range(0, len(frames) - n + 1, n):
            rows = [row for _, rr in items[s:s + n] for row in rr]
            vecs.append(unit(Z[rows].mean(0)))
            labels.append(oc)
            counts.append(n)
    return np.stack(vecs), np.array(labels), len(frames) if by_route else 0


def evaluate(reg, qry, P, ids, n, Zreg, Zqry):
    Xq, y, _ = blocks(qry, Zqry, n)
    S = Xq @ P.T
    pos = np.array([int(np.where(ids == v)[0][0]) for v in y])
    corr = ids[S.argmax(1)] == y
    gen = S[np.arange(len(y)), pos]
    imp = S.copy()
    imp[np.arange(len(y)), pos] = -2
    imp = imp.max(1)
    auc, eer = cn.auc_eer(gen, imp)
    return {"n": n, "blocks": int(len(y)), "rank1": float(corr.mean()),
            "auc": float(auc), "eer": float(eer),
            "genuine_med": float(np.median(gen)), "impostor_med": float(np.median(imp))}


def length_stats():
    res = {}
    for s, d in SESSIONS.items():
        vals, seen = {}, set()
        with open(os.path.join(CAP, d, "segments.csv"), newline="", encoding="utf-8") as f:
            for r in csv.DictReader(f):
                if r["seg_type"] != "OUT" or r["valid"] != "1":
                    continue
                key = (int(r["round"]), int(r["in_ch"]), int(r["out_ch"]), int(r["frame"]))
                if key in seen:
                    continue
                seen.add(key)
                vals.setdefault(int(r["out_ch"]), []).append(float(r["span_ref_m"]))
        res[s] = {int(i): {"median_m": float(statistics.median(v)),
                           "sd_m": float(statistics.pstdev(v)), "n": len(v)}
                  for i, v in vals.items()}
    return res


def main():
    torch.set_num_threads(4)
    device = torch.device("cpu")
    data = {k: load(k) for k in SESSIONS}
    raw = {k: d["X"] / (np.linalg.norm(d["X"], axis=1, keepdims=True) + 1e-12)
           for k, d in data.items()}

    model = cn.Encoder(64)
    model.load_state_dict(torch.load(MODEL, map_location="cpu"))
    model.eval()
    emb = {k: cn.embedding(model, d["X"], device) for k, d in data.items()}

    ids = np.arange(1, 9)
    result = {"rolling": {}, "length": length_stats()}

    for a, b in PAIRS:
        result["rolling"]["%s→%s" % (a, b)] = {"raw": [], "cnn": []}
        for mode, Z in (("raw", raw), ("cnn", emb)):
            P = np.stack([unit(Z[a][data[a]["out_ch"] == i].mean(0)) for i in ids])
            for n in NS:
                r = evaluate(data[a], data[b], P, ids, n, Z[a], Z[b])
                result["rolling"]["%s→%s" % (a, b)][mode].append(r)
                print("%s→%s %-3s N=%d 块 %4d rank1 %.3f AUC %.3f gen %.3f imp %.3f"
                      % (a, b, mode, n, r["blocks"], r["rank1"], r["auc"],
                         r["genuine_med"], r["impostor_med"]))

    # 最近长度匹配（会话间）
    med = {s: [result["length"][s][str(i)]["median_m"] if str(i) in result["length"][s]
               else result["length"][s][i]["median_m"] for i in range(1, 9)] for s in SESSIONS}
    match = {}
    for a in SESSIONS:
        for b in SESSIONS:
            if a < b:
                pred = [min(range(8), key=lambda j: abs(med[a][i] - med[b][j])) for i in range(8)]
                match["%s→%s" % (a, b)] = {"rank1": sum(1 for i in range(8) if pred[i] == i),
                                            "pred": [p + 1 for p in pred]}
                print("长度匹配 %s→%s rank1 %d/8 %s" % (a, b, match["%s→%s" % (a, b)]["rank1"],
                                                        match["%s→%s" % (a, b)]["pred"]))
    result["length_match"] = match

    with open(RESULT, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("写出", RESULT)


if __name__ == "__main__":
    main()
