# -*- coding: utf-8 -*-
"""离线稳健性与 θ 敏感度扫描（raw patch，产品判决单元）。

直接读原始帧，按产品口径提取 0% 不重叠 2048 窗，再逐窗扰动：
  - 窗起点抖动 ±1/2/4/8 点（边缘复制）；
  - 线性倾斜 ±1/2 dB；
  - 基础工作点 θ=0.1123；另做 θ 扫描。
会话：11-18 / 11-19 / 12-04；原型用 v1 模型（12-01 注册）。
"""
from __future__ import annotations

import base64
import json
import os
import sys

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
import window_overlap_eval as W

OUTDIR = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
MODEL = os.path.join(PROJECT, "products", "detection", "config", "puf_apc_raw_v1.json")
SESSIONS = ("11-18", "11-19", "12-04")
N_FRAMES = 8
THETA = 0.11230240419507026
SHIFTS = (-8, -4, -2, -1, 0, 1, 2, 4, 8)
TILTS = (-2.0, -1.0, 0.0, 1.0, 2.0)
SWEEP = (0.06, 0.08, 0.10, 0.1123, 0.13, 0.15, 0.18, 0.20, 0.25)


def decode_model():
    with open(MODEL, encoding="utf-8") as f:
        model = json.load(f)
    patches = int(model["patches"])
    points = int(model["patch_points"])
    protos = []
    for text in model["prototypes"]:
        p = np.frombuffer(base64.b64decode(text), dtype="<f4").astype(np.float64)
        protos.append(p.reshape(patches, points))
    return np.stack(protos)


def raw_windows(levels, anchor="P8", near="P7"):
    ap = W.maxw(levels, W.native(W.ANCHOR[anchor][0]), W.native(W.ANCHOR[anchor][1]))
    np_ = W.maxw(levels, W.native(W.ANCHOR[near][0]), W.native(W.ANCHOR[near][1]))
    span = W.SPAN["S2" if anchor == "P4" else "OUT"]
    if not (span[0] <= (ap - np_) / W.A <= span[1]):
        return []
    end_idx = int(np.floor((ap - W.GUARD) / W.PITCH))
    near_idx = int(np.ceil((np_ + W.GUARD) / W.PITCH))
    idx = end_idx - W.W
    wins = []
    while idx >= near_idx:
        wins.append(levels[idx:idx + W.W].copy())
        idx -= 512
    return wins[::4]


def load_blocks(name):
    directory, rounds = W.SESS[name]
    root = os.path.join(W.CAP, directory)
    frames = {}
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
                wins = raw_windows(levels)
                if not wins:
                    continue
                frames.setdefault((ri, oc, fr), {})[ic] = np.stack(wins).astype(np.float32)

    blocks = {}
    groups = {}
    for (rd, oc, fr), by_in in frames.items():
        for ic, wins in by_in.items():
            groups.setdefault((rd, ic, oc), []).append((fr, wins))
    for (rd, ic, oc), items in groups.items():
        items.sort(key=lambda x: x[0])
        fvals = [fr for fr, _ in items]
        for ci, s in enumerate(range(0, len(fvals) - N_FRAMES + 1, N_FRAMES)):
            chunk = set(fvals[s:s + N_FRAMES])
            wins = [w for fr, w in items if fr in chunk]
            if not wins:
                continue
            blocks.setdefault((rd, oc, ci), {})[ic] = np.concatenate(wins, axis=0)
    return blocks


def perturb(v, shift, tilt):
    if shift > 0:
        v = np.concatenate([v[shift:], np.repeat(v[-1:], shift)])
    elif shift < 0:
        v = np.concatenate([np.repeat(v[:1], -shift), v[:shift]])
    if tilt != 0.0:
        v = v + np.linspace(-0.5 * tilt, 0.5 * tilt, len(v))
    return v


def route_scores(windows, protos, shift, tilt):
    patches, points = protos.shape[1], protos.shape[2]
    sums = np.zeros((patches, points), dtype=np.float64)
    used = 0
    for raw in windows:
        v = perturb(raw.astype(np.float64), shift, tilt)
        p = v.reshape(patches, points)
        p = p - p.mean(axis=1, keepdims=True)
        sd = p.std(axis=1, keepdims=True)
        if np.any(sd <= 1e-9):
            continue
        sums += p / sd
        used += 1
    if used < 4:
        return None
    means = sums / used
    norms = np.linalg.norm(means, axis=1, keepdims=True)
    means = means / np.where(norms > 1e-12, norms, 1.0)
    cos = np.einsum("pk,ipk->ip", means, protos)
    return np.median(cos, axis=1)


def wilson(k, n, z=1.96):
    if n <= 0:
        return [0.0, 0.0]
    p = k / n
    den = 1 + z * z / n
    c = (p + z * z / (2 * n)) / den
    h = z * np.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / den
    return [float(max(0.0, c - h)), float(min(1.0, c + h))]


def summarize(rows, theta):
    n = len(rows)
    if n == 0:
        return {"n": 0}
    rank1 = float(np.mean([r["best"] == r["true"] for r in rows]))
    fn = int(np.sum([r["genuine"] < theta for r in rows]))
    fm = int(np.sum([r["impostor_max"] >= theta for r in rows]))
    gen = np.array([r["genuine"] for r in rows])
    imp = np.array([r["impostor_max"] for r in rows])
    theta1 = float(np.percentile(gen, 1))
    fmr1 = int(np.sum(imp >= theta1))
    return {
        "n": int(n), "rank1": rank1,
        "fnir": float(fn / n), "fmr": float(fm / n),
        "fnir_count": int(fn), "fmr_count": int(fm),
        "genuine_median": float(np.median(gen)),
        "genuine_p10": float(np.percentile(gen, 10)),
        "impostor_p90": float(np.percentile(imp, 90)),
        "fmr_at_fnir1": float(fmr1 / n),
        "fnir_wilson95": wilson(fn, n),
        "fmr_wilson95": wilson(fm, n),
    }


def score_row(scores, true):
    best = int(np.argmax(scores))
    return {
        "true": int(true), "best": best,
        "genuine": float(scores[true]),
        "impostor_max": float(np.max(np.delete(scores, true))),
        "best_score": float(scores[best]),
    }


def evaluate(blocks, protos, shift, tilt):
    rows = []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        scores = []
        for ic, windows in sorted(routes.items()):
            s = route_scores(windows, protos, shift, tilt)
            if s is not None:
                scores.append(s)
        if len(scores) < 4:
            continue
        merged = np.median(np.stack(scores), axis=0)
        rows.append(score_row(merged, oc - 1))
    return rows


def sweep(rows, thetas):
    gen = np.array([r["genuine"] for r in rows])
    imp = np.array([r["impostor_max"] for r in rows])
    return [{"theta": float(t), "fnir": float(np.mean(gen < t)),
             "fmr": float(np.mean(imp >= t))} for t in thetas]


def safe_range(curve):
    ok = [c["theta"] for c in curve if c["fnir"] <= 0.05 and c["fmr"] <= 0.01]
    return [min(ok), max(ok)] if ok else None


def main():
    protos = decode_model()
    print("protos", protos.shape)
    blocks = {s: load_blocks(s) for s in SESSIONS}
    print("sessions loaded:", ", ".join(SESSIONS))

    result = {
        "protocol": "raw 0% windows from frames; per-window perturb; product route/OUT aggregation",
        "theta": THETA,
        "shifts": list(SHIFTS),
        "tilts": list(TILTS),
        "base": {},
        "shift": {},
        "tilt": {},
        "sweep": {},
    }

    for s in SESSIONS:
        base_rows = evaluate(blocks[s], protos, 0, 0.0)
        result["base"][s] = summarize(base_rows, THETA)
        curve = sweep(base_rows, SWEEP)
        result["sweep"][s] = {"curve": curve,
                             "safe_range_fnir5_fmr1": safe_range(curve)}

        result["shift"][s] = {}
        for shift in SHIFTS:
            result["shift"][s]["%+d" % shift] = summarize(
                evaluate(blocks[s], protos, shift, 0.0), THETA)

        result["tilt"][s] = {}
        for tilt in TILTS:
            result["tilt"][s]["%+.1f" % tilt] = summarize(
                evaluate(blocks[s], protos, 0, tilt), THETA)

    path = os.path.join(OUTDIR, "robustness_sweep_20261209.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("离线稳健性（θ=0.1123，产品判决单元）")
    for s in SESSIONS:
        b = result["base"][s]
        line("  %-5s base n=%2d rank1 %.3f FNIR %.3f FMR %.3f gen_med %.4f p10 %.4f"
             % (s, b["n"], b["rank1"], b["fnir"], b["fmr"],
                b["genuine_median"], b["genuine_p10"]))
        bad_shift = [k for k, v in result["shift"][s].items()
                     if v["rank1"] < b["rank1"] - 1e-9 or v["fnir"] > b["fnir"] + 0.03]
        bad_tilt = [k for k, v in result["tilt"][s].items()
                    if v["rank1"] < b["rank1"] - 1e-9 or v["fnir"] > b["fnir"] + 0.03]
        line("    抖动异常: %s" % (" ".join(bad_shift) if bad_shift else "无"))
        line("    倾斜异常: %s" % (" ".join(bad_tilt) if bad_tilt else "无"))

    line("")
    line("θ 扫描（FMR≤1% 且 FNIR≤5% 的安全区间）")
    for s in SESSIONS:
        b = result["base"][s]
        rng = result["sweep"][s]["safe_range_fnir5_fmr1"]
        line("  %-5s base θ=0.1123 FNIR %.3f FMR %.3f；安全区间 %s"
             % (s, b["fnir"], b["fmr"],
                "无" if rng is None else "[%.3f, %.3f]" % (rng[0], rng[1])))

    with open(os.path.join(OUTDIR, "robustness_sweep_20261209.log"),
              "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
