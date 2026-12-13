# -*- coding: utf-8 -*-
"""窗口点数对照：2048 / 1024 / 512（raw patch，产品判决单元）。

变体：
  2048_8x256（现行）、1024_4x256、512_2x256（固定 patch 宽度 256，减少 patch 数）；
  1024_8x128、512_8x64（固定 8 patch，缩小 patch 宽度）。
注册 12-01；测试 11-18 / 11-19 / 12-04；同 OUT 合并 8 条 IN 路由，N=8 帧。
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
SESSIONS = ("12-01", "11-18", "11-19", "12-04")
TEST_SESSIONS = ("11-18", "11-19", "12-04")
N_FRAMES = 8
THETA = 0.11230240419507026
VARIANTS = (
    ("2048_8x256", 2048, 8, 256),
    ("1024_4x256", 1024, 4, 256),
    ("512_2x256", 512, 2, 256),
    ("1024_8x128", 1024, 8, 128),
    ("512_8x64", 512, 8, 64),
)


def raw_windows(levels, width):
    ap = W.maxw(levels, W.native(W.ANCHOR["P8"][0]), W.native(W.ANCHOR["P8"][1]))
    np_ = W.maxw(levels, W.native(W.ANCHOR["P7"][0]), W.native(W.ANCHOR["P7"][1]))
    if not (W.SPAN["OUT"][0] <= (ap - np_) / W.A <= W.SPAN["OUT"][1]):
        return []
    end_idx = int(np.floor((ap - W.GUARD) / W.PITCH))
    near_idx = int(np.ceil((np_ + W.GUARD) / W.PITCH))
    idx = end_idx - width
    wins = []
    while idx >= near_idx:
        wins.append(levels[idx:idx + width])
        idx -= width
    return wins


def load_variants(name):
    directory, rounds = W.SESS[name]
    root = os.path.join(W.CAP, directory)
    groups = {label: {} for label, _, _, _ in VARIANTS}
    for ri, rn in enumerate(rounds, 1):
        rd = os.path.join(root, rn) if rn else root
        if not os.path.isdir(rd):
            continue
        for route in sorted(os.listdir(rd)):
            path = os.path.join(rd, route)
            if not os.path.isdir(path) or not route.startswith("in"):
                continue
            ic, oc = int(route[2:4]), int(route[8:10])
            for fn in sorted(os.listdir(path)):
                if not fn.startswith("frame_"):
                    continue
                fr = int(fn[6:9])
                levels = np.fromfile(os.path.join(path, fn), dtype="<f8")
                for label, width, _, _ in VARIANTS:
                    wins = raw_windows(levels, width)
                    if wins:
                        groups[label].setdefault((ri, ic, oc), []).append(
                            (fr, np.stack(wins).astype(np.float32)))

    blocks = {label: {} for label, _, _, _ in VARIANTS}
    for label, items in groups.items():
        for (rd, ic, oc), rows in items.items():
            rows.sort(key=lambda x: x[0])
            frames = [fr for fr, _ in rows]
            for ci, s in enumerate(range(0, len(frames) - N_FRAMES + 1, N_FRAMES)):
                chunk = set(frames[s:s + N_FRAMES])
                wins = [w for fr, w in rows if fr in chunk]
                if wins:
                    blocks[label].setdefault((rd, oc, ci), {})[ic] = np.concatenate(wins, axis=0)
    return blocks


def normalize_patch(raw, patches, points):
    p = raw.reshape(patches, points)
    p = p - p.mean(axis=1, keepdims=True)
    p = p / (p.std(axis=1, keepdims=True) + 1e-12)
    return p


def build_protos(blocks, patches, points):
    sums = np.zeros((8, patches, points), dtype=np.float64)
    counts = np.zeros(8, dtype=np.int64)
    for (rd, oc, ci), routes in blocks.items():
        for ic, wins in routes.items():
            for raw in wins:
                sums[oc - 1] += normalize_patch(raw.astype(np.float64), patches, points)
                counts[oc - 1] += 1
    protos = []
    for i in range(8):
        p = sums[i] / max(counts[i], 1)
        p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
        protos.append(p)
    return np.stack(protos)


def route_scores(wins, protos, patches, points):
    sums = np.zeros((patches, points), dtype=np.float64)
    used = 0
    for raw in wins:
        p = normalize_patch(raw.astype(np.float64), patches, points)
        sd = p.std(axis=1, keepdims=True)
        if np.any(sd <= 1e-9):
            continue
        sums += p
        used += 1
    if used < 4:
        return None
    means = sums / used
    norms = np.linalg.norm(means, axis=1, keepdims=True)
    means = means / np.where(norms > 1e-12, norms, 1.0)
    cos = np.einsum("pk,ipk->ip", means, protos)
    return np.median(cos, axis=1)


def evaluate(blocks, protos, patches, points):
    rows = []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        scores = []
        for ic, wins in sorted(routes.items()):
            s = route_scores(wins, protos, patches, points)
            if s is not None:
                scores.append(s)
        if len(scores) < 4:
            continue
        merged = np.median(np.stack(scores), axis=0)
        true = oc - 1
        best = int(np.argmax(merged))
        rows.append({"true": true, "best": best,
                     "genuine": float(merged[true]),
                     "impostor_max": float(np.max(np.delete(merged, true))),
                     "best_score": float(merged[best])})
    return rows


def auc_eer(gen, imp):
    gen = np.asarray(gen)
    imp = np.asarray(imp)
    allv = np.concatenate([gen, imp])
    order = np.argsort(allv)
    ranks = np.empty(len(allv), dtype=np.float64)
    ranks[order] = np.arange(1, len(allv) + 1)
    auc = (ranks[:len(gen)].sum() - len(gen) * (len(gen) + 1) / 2.0) / (len(gen) * len(imp))
    best = 1.0
    eer = 0.0
    for t in np.unique(allv):
        fnr = np.mean(gen < t)
        fpr = np.mean(imp >= t)
        if abs(fnr - fpr) < best:
            best = abs(fnr - fpr)
            eer = (fnr + fpr) / 2.0
    return float(auc), float(eer)


def summarize(rows):
    n = len(rows)
    rank1 = float(np.mean([r["best"] == r["true"] for r in rows]))
    gen = np.array([r["genuine"] for r in rows])
    imp = np.array([r["impostor_max"] for r in rows])
    auc, eer = auc_eer(gen, imp)
    theta1 = float(np.percentile(gen, 1))
    return {
        "n": int(n), "rank1": rank1, "auc": auc, "eer": eer,
        "genuine_median": float(np.median(gen)),
        "genuine_p10": float(np.percentile(gen, 10)),
        "impostor_median": float(np.median(imp)),
        "impostor_p90": float(np.percentile(imp, 90)),
        "fmr_at_fnir1": float(np.mean(imp >= theta1)),
        "fnir_at_theta": float(np.mean(gen < THETA)),
        "fmr_at_theta": float(np.mean(imp >= THETA)),
    }


def main():
    result = {"protocol": "raw patch; same-OUT 8 IN routes; N=8; non-overlap windows",
              "variants": {label: {"width": w, "patches": p, "points": pp}
                           for label, w, p, pp in VARIANTS},
              "test": {}}
    prototypes = {}
    reg_blocks = load_variants("12-01")
    for label, width, patches, points in VARIANTS:
        prototypes[label] = build_protos(reg_blocks[label], patches, points)
        print("protos", label, prototypes[label].shape)

    blocks_by_session = {s: load_variants(s) for s in TEST_SESSIONS}
    for label, width, patches, points in VARIANTS:
        result["test"][label] = {}
        for s in TEST_SESSIONS:
            rows = evaluate(blocks_by_session[s][label], prototypes[label], patches, points)
            result["test"][label][s] = summarize(rows)

    path = os.path.join(OUTDIR, "window_length_raw_20261209.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("窗口点数对照（raw patch，产品判决单元）")
    line("  %-12s %-6s %7s %7s %7s %9s %9s %9s %9s" %
         ("variant", "session", "rank1", "AUC", "EER", "gen_med", "gen_p10", "FMR@θ", "imp_p90"))
    for label, _, _, _ in VARIANTS:
        for s in TEST_SESSIONS:
            v = result["test"][label][s]
            line("  %-12s %-6s %7.3f %7.3f %7.3f %9.4f %9.4f %9.3f %9.3f" %
                 (label, s, v["rank1"], v["auc"], v["eer"],
                  v["genuine_median"], v["genuine_p10"],
                  v["fmr_at_theta"], v["impostor_p90"]))

    with open(os.path.join(OUTDIR, "window_length_raw_20261209.log"),
              "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
