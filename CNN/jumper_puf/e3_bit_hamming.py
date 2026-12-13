# -*- coding: utf-8 -*-
"""E3：1-bit / 相邻差分 + 汉明（研究线，不落产品）。

对比：全波形余弦基线 vs 相邻差分符号 1-bit / 1024 / 512 位汉明相似度。
协议：产品判决单元（同 OUT 8 条 IN 路由，N=8 帧，0% 窗）；注册 12-01。
"""
from __future__ import annotations

import json
import os
import sys

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
import window_overlap_eval as W

OUTDIR = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
SESSIONS = ("11-18", "11-19", "12-04")
N_FRAMES = 8
SMOOTHS = (0, 2, 4)
BIT_TARGETS = (2048, 1024, 512)


def route_blocks_full(data, n):
    q = data["0"]["OUT"]
    groups = {}
    for r in range(len(q["frame"])):
        key = (int(q["round"][r]), int(q["in"][r]), int(q["out"][r]))
        groups.setdefault(key, []).append(r)
    blocks = {}
    for (rd, ic, oc), rows in groups.items():
        rows.sort(key=lambda i: (int(q["frame"][i]), i))
        frames = sorted(set(int(q["frame"][i]) for i in rows))
        for ci, s in enumerate(range(0, len(frames) - n + 1, n)):
            chunk = set(frames[s:s + n])
            rr = [i for i in rows if int(q["frame"][i]) in chunk]
            v = q["full"][rr].mean(0)
            v = v / (np.linalg.norm(v) + 1e-12)
            blocks.setdefault((rd, oc, ci), {})[ic] = v.astype(np.float64)
    return blocks


def smooth(x, window):
    if window <= 1:
        return x
    kernel = np.ones(window) / window
    return np.convolve(x, kernel, mode="same")


def bits_of(v, smooth_window, target):
    d = np.diff(smooth(v, smooth_window)) > 0
    if target >= len(d):
        return d
    block = len(d) // target
    if block < 2:
        return d[:target]
    return d[:target * block].reshape(target, block).mean(axis=1) >= 0.5


def hamming_sim(a, b):
    n = min(len(a), len(b))
    return float(np.mean(a[:n] == b[:n]))


def auc_eer(gen, imp):
    gen = np.asarray(gen)
    imp = np.asarray(imp)
    if len(gen) == 0 or len(imp) == 0:
        return float("nan"), float("nan")
    allv = np.concatenate([gen, imp])
    order = np.argsort(allv)
    ranks = np.empty(len(allv), dtype=np.float64)
    ranks[order] = np.arange(1, len(allv) + 1)
    auc = (ranks[:len(gen)].sum() - len(gen) * (len(gen) + 1) / 2.0) / (len(gen) * len(imp))
    thresholds = np.unique(allv)
    best = 1.0
    eer = 0.0
    for t in thresholds:
        fnr = np.mean(gen < t)
        fpr = np.mean(imp >= t)
        if abs(fnr - fpr) < best:
            best = abs(fnr - fpr)
            eer = (fnr + fpr) / 2.0
    return float(auc), float(eer)


def summarize(rows, theta=None):
    n = len(rows)
    rank1 = float(np.mean([r["best"] == r["true"] for r in rows]))
    gen = np.array([r["genuine"] for r in rows])
    imp = np.array([r["impostor_max"] for r in rows])
    auc, eer = auc_eer(gen, imp)
    theta1 = float(np.percentile(gen, 1))
    fmr1 = float(np.mean(imp >= theta1))
    out = {"n": int(n), "rank1": rank1, "auc": auc, "eer": eer,
           "genuine_median": float(np.median(gen)),
           "genuine_p10": float(np.percentile(gen, 10)),
           "impostor_median": float(np.median(imp)),
           "fmr_at_fnir1": fmr1}
    if theta is not None:
        out["fnir_at_theta"] = float(np.mean(gen < theta))
        out["fmr_at_theta"] = float(np.mean(imp >= theta))
    return out


def score_row(scores, true):
    best = int(np.argmax(scores))
    return {"true": int(true), "best": best,
            "genuine": float(scores[true]),
            "impostor_max": float(np.max(np.delete(scores, true))),
            "best_score": float(scores[best])}


def evaluate(blocks, template_bits, template_vec, smooth_window, target, mode):
    rows = []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        if len(routes) < 4:
            continue
        scores = []
        for ic, v in sorted(routes.items()):
            if mode == "cosine":
                s = template_vec @ v
            else:
                qb = bits_of(v, smooth_window, target)
                s = np.array([hamming_sim(qb, tb) for tb in template_bits])
            scores.append(s)
        merged = np.median(np.stack(scores), axis=0)
        rows.append(score_row(merged, oc - 1))
    return rows


def main():
    reg = W.load_session("12-01")
    rq = reg["0"]["OUT"]
    templates = []
    for j in range(1, 9):
        v = rq["full"][rq["out"] == j].mean(0)
        templates.append(v / (np.linalg.norm(v) + 1e-12))
    template_vec = np.stack(templates)

    data = {s: W.load_session(s) for s in SESSIONS}
    blocks = {s: route_blocks_full(data[s], N_FRAMES) for s in SESSIONS}
    print("sessions loaded:", ", ".join(SESSIONS))

    result = {"protocol": "1-bit adjacent-difference sign / Hamming; product unit",
              "smooths": list(SMOOTHS), "bits": list(BIT_TARGETS),
              "cosine": {}, "hamming": {}}

    for s in SESSIONS:
        result["cosine"][s] = summarize(
            evaluate(blocks[s], None, template_vec, 0, 0, "cosine"))

    for smooth_window in SMOOTHS:
        for target in BIT_TARGETS:
            key = "s%d_b%d" % (smooth_window, target)
            tbits = [bits_of(v, smooth_window, target) for v in template_vec]
            result["hamming"][key] = {}
            for s in SESSIONS:
                result["hamming"][key][s] = summarize(
                    evaluate(blocks[s], tbits, template_vec, smooth_window, target, "bit"))

    path = os.path.join(OUTDIR, "decision_bit_hamming_20261209.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("E3 1-bit / 汉明（产品判决单元）")
    line("  %-10s %-6s %7s %7s %7s %9s" %
         ("config", "session", "rank1", "AUC", "EER", "FMR@1%"))
    for s in SESSIONS:
        v = result["cosine"][s]
        line("  %-10s %-6s %7.3f %7.3f %7.3f %9.3f" %
             ("cosine", s, v["rank1"], v["auc"], v["eer"], v["fmr_at_fnir1"]))
    for key, per in result["hamming"].items():
        for s in SESSIONS:
            v = per[s]
            line("  %-10s %-6s %7.3f %7.3f %7.3f %9.3f" %
                 (key, s, v["rank1"], v["auc"], v["eer"], v["fmr_at_fnir1"]))

    with open(os.path.join(OUTDIR, "decision_bit_hamming_20261209.log"),
              "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
