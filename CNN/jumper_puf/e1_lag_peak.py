# -*- coding: utf-8 -*-
"""E1：互相关 ±lag + 峰形态（raw 模板线）。

协议：
  注册 12-01；模板 = 同身份全部 0% 全波形窗的均值，L2 归一化；
  查询 11-18/11-19/12-04；同一 OUT 合并 8 条 IN 路由，每路由 N=8 帧、
  每帧全部 0% 窗，先对帧求均值再与模板做互相关。
  零 lag 基线 vs lag ∈ {±2, ±4, ±8, ±16, ±32} 点取最大相关。
  峰形态：主峰/次峰比、≥0.8×主峰数、主峰宽度（0.9×主峰连续宽度）。

判据（SDD §5.2）：
  同源 p10 提升 >=0.02，或 11-19 rank-1 提升 >=1 pp；
  异源 p90 上升 <=0.01。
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
THETA = 0.11230240419507026
FFT_SIZE = 4096
LAGS = (0, 2, 4, 8, 16, 32, -2, -4, -8, -16, -32)
PEAK_HALF = 64
EXCLUDE = 3


def load_templates():
    data = W.load_session("12-01")
    q = data["0"]["OUT"]
    templates = []
    for j in range(1, 9):
        v = q["full"][q["out"] == j].mean(0)
        v = v / (np.linalg.norm(v) + 1e-12)
        templates.append(v)
    return np.stack(templates)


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


def lag_scores(vec, template_fft):
    window_fft = np.fft.rfft(vec, n=FFT_SIZE)
    corr = np.fft.irfft(template_fft * np.conj(window_fft), n=FFT_SIZE, axis=1)
    indices = [lag if lag >= 0 else FFT_SIZE + lag for lag in LAGS]
    return corr[:, indices].max(axis=1), corr[:, 0], corr


def peak_features(corr_best):
    curve = np.concatenate([corr_best[-PEAK_HALF:], corr_best[:PEAK_HALF + 1]])
    lo, hi = PEAK_HALF - 40, PEAK_HALF + 41
    main_idx = int(np.argmax(curve[lo:hi])) + lo
    main = float(curve[main_idx])
    if main <= 1e-9:
        return {"ratio": 1e9, "count80": 0, "width": 0, "main": main}

    mask = np.ones(len(curve), dtype=bool)
    mask[max(0, main_idx - EXCLUDE):main_idx + EXCLUDE + 1] = False
    second = float(curve[mask].max()) if mask.any() else 0.0
    local = ((curve[1:-1] >= curve[:-2]) & (curve[1:-1] >= curve[2:])
             & (curve[1:-1] >= 0.8 * main))
    left = main_idx
    while left > 0 and curve[left - 1] >= 0.9 * main:
        left -= 1
    right = main_idx
    while right + 1 < len(curve) and curve[right + 1] >= 0.9 * main:
        right += 1
    return {
        "ratio": float(second / main),
        "count80": int(local.sum()),
        "width": int(right - left + 1),
        "main": main,
    }


def score_row(scores, true):
    best = int(np.argmax(scores))
    return {
        "true": int(true), "best": best,
        "genuine": float(scores[true]),
        "impostor_max": float(np.max(np.delete(scores, true))),
        "best_score": float(scores[best]),
    }


def wilson(k, n, z=1.96):
    if n <= 0:
        return [0.0, 0.0]
    p = k / n
    den = 1 + z * z / n
    c = (p + z * z / (2 * n)) / den
    h = z * np.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / den
    return [float(max(0.0, c - h)), float(min(1.0, c + h))]


def summarize(rows, mode, theta):
    n = len(rows)
    if n == 0:
        return {"n": 0}
    rank1 = float(np.mean([r[mode]["best"] == r[mode]["true"] for r in rows]))
    fn = int(np.sum([r[mode]["genuine"] < theta for r in rows]))
    fm = int(np.sum([r[mode]["impostor_max"] >= theta for r in rows]))
    mis = int(np.sum([(r[mode]["best_score"] >= theta) and (r[mode]["best"] != r[mode]["true"])
                      for r in rows]))
    gen = np.array([r[mode]["genuine"] for r in rows])
    imp = np.array([r[mode]["impostor_max"] for r in rows])
    theta1 = float(np.percentile(gen, 1))
    fmr1 = int(np.sum(imp >= theta1))
    return {
        "n": int(n), "theta": float(theta),
        "rank1": rank1,
        "fnir": float(fn / n), "fmr": float(fm / n), "misid": float(mis / n),
        "fnir_count": int(fn), "fmr_count": int(fm), "misid_count": int(mis),
        "genuine_median": float(np.median(gen)),
        "genuine_p5": float(np.percentile(gen, 5)),
        "genuine_p10": float(np.percentile(gen, 10)),
        "impostor_median": float(np.median(imp)),
        "impostor_p90": float(np.percentile(imp, 90)),
        "impostor_p95": float(np.percentile(imp, 95)),
        "fnir1_threshold": theta1,
        "fmr_at_fnir1": float(fmr1 / n),
        "fmr_at_fnir1_count": int(fmr1),
        "fnir_wilson95": wilson(fn, n),
        "fmr_wilson95": wilson(fm, n),
    }


def feature_summary(rows):
    if not rows:
        return {}
    ratio = np.array([r["features"]["ratio"] for r in rows])
    width = np.array([r["features"]["width"] for r in rows])
    count = np.array([r["features"]["count80"] for r in rows])
    return {
        "n": int(len(rows)),
        "ratio_p10": float(np.percentile(ratio, 10)),
        "ratio_median": float(np.median(ratio)),
        "ratio_p90": float(np.percentile(ratio, 90)),
        "width_p10": float(np.percentile(width, 10)),
        "width_median": float(np.median(width)),
        "count80_median": float(np.median(count)),
    }


def main():
    templates = load_templates()
    template_fft = np.fft.rfft(templates, n=FFT_SIZE, axis=1)
    print("templates", templates.shape, "lags", LAGS)

    data = {s: W.load_session(s) for s in SESSIONS}
    print("sessions loaded:", ", ".join(SESSIONS))
    result = {
        "protocol": "full-waveform templates; same-OUT 8 IN routes, N=8 frames, "
                    "frame mean then cross-correlation; zero vs max-lag",
        "theta": THETA,
        "lags": list(LAGS),
        "zero": {},
        "lag": {},
        "peak_features": {},
        "delta": {},
        "judgement": {},
    }

    for s in SESSIONS:
        blocks = route_blocks_full(data[s], N_FRAMES)
        rows = []
        for (rd, oc, ci), routes in sorted(blocks.items()):
            items = sorted(routes.items())
            if len(items) < 4:
                continue
            zero_scores, lag_score_list, feats = [], [], []
            for ic, v in items:
                scores, zero, corr = lag_scores(v, template_fft)
                best = int(np.argmax(scores))
                zero_scores.append(zero)
                lag_score_list.append(scores)
                feats.append(peak_features(corr[best]))
            zero = np.median(np.stack(zero_scores), axis=0)
            lag = np.median(np.stack(lag_score_list), axis=0)
            true = oc - 1
            rows.append({
                "round": rd, "out": oc, "chunk": ci,
                "zero": score_row(zero, true),
                "lag": score_row(lag, true),
                "features": {
                    "ratio": float(np.median([f["ratio"] for f in feats])),
                    "count80": float(np.median([f["count80"] for f in feats])),
                    "width": float(np.median([f["width"] for f in feats])),
                },
            })
        result["zero"][s] = summarize(rows, "zero", THETA)
        result["lag"][s] = summarize(rows, "lag", THETA)
        result["peak_features"][s] = feature_summary(rows)

    z19 = result["zero"]["11-19"]
    l19 = result["lag"]["11-19"]
    result["delta"] = {
        "genuine_p10_11_19": l19["genuine_p10"] - z19["genuine_p10"],
        "genuine_median_11_19": l19["genuine_median"] - z19["genuine_median"],
        "rank1_11_19": l19["rank1"] - z19["rank1"],
        "impostor_p90_11_19": l19["impostor_p90"] - z19["impostor_p90"],
    }
    d = result["delta"]
    p10_ok = d["genuine_p10_11_19"] >= 0.02
    rank1_ok = d["rank1_11_19"] >= 0.01
    imp_ok = d["impostor_p90_11_19"] <= 0.01
    result["judgement"] = {
        "p10_gain_ge_002": bool(p10_ok),
        "rank1_gain_ge_01": bool(rank1_ok),
        "primary_ok": bool((p10_ok or rank1_ok) and imp_ok),
        "impostor_p90_rise_le_001": bool(imp_ok),
        "pass": bool((p10_ok or rank1_ok) and imp_ok),
    }

    path = os.path.join(OUTDIR, "decision_ablation_lag_20261208.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("E1 互相关 ±lag（产品判决单元）")
    line("  %-6s %-5s %3s %7s %7s %7s %9s %9s %9s %9s" %
         ("session", "mode", "n", "rank1", "FNIR", "FMR",
          "gen_med", "gen_p10", "imp_p90", "FMR@1%"))
    for s in SESSIONS:
        for mode in ("zero", "lag"):
            v = result[mode][s]
            line("  %-6s %-5s %3d %7.3f %7.3f %7.3f %9.4f %9.4f %9.4f %9.4f" %
                 (s, mode, v["n"], v["rank1"], v["fnir"], v["fmr"],
                  v["genuine_median"], v["genuine_p10"], v["impostor_p90"],
                  v["fmr_at_fnir1"]))
    line("")
    line("11-19 lag vs zero：p10 %+.4f，同源中位 %+.4f，rank1 %+.3f，异源 p90 %+.4f" %
         (d["genuine_p10_11_19"], d["genuine_median_11_19"],
          d["rank1_11_19"], d["impostor_p90_11_19"]))
    line("E1 判据：p10>=0.02 %s，rank1>=1pp %s，异源 p90<=+0.01 %s；结论 %s" %
         (p10_ok, rank1_ok, imp_ok,
          "PASS" if result["judgement"]["pass"] else "FAIL"))
    line("")
    line("峰形态（lag 模式，按会话）")
    for s in SESSIONS:
        f = result["peak_features"][s]
        line("  %-6s ratio p10/med/p90 %.3f/%.3f/%.3f，width med %.1f，count80 med %.1f" %
             (s, f["ratio_p10"], f["ratio_median"], f["ratio_p90"],
              f["width_median"], f["count80_median"]))

    with open(os.path.join(OUTDIR, "decision_ablation_lag_20261208.log"),
              "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
