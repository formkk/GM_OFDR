# -*- coding: utf-8 -*-
"""Gate 3：重插复核 + 4 根仿真未注册跳线的开集评估。

判决单元与产品 C#（PufRawEvaluator + MetricTableRunner）对齐：
  同一 OUT 的 8 条 IN 路由；每条路由 N=8 帧、每帧全部 0% 不重叠 2048 窗；
  路由内跨窗平均 patch -> 逐 patch 余弦 -> 8 个 patch 取中位数；
  同一 OUT 的 8 条路由逐身份取中位数 -> 最佳身份 -> 与 theta 比较。

数据：11-18（跨天、未重插）、11-19（跨天 + 重插）、12-04（同域、未重插）。
仿真未知：4 个合成身份。对 12-01 的供体身份均值 patch 做傅里叶相位随机化，
保留功率谱/幅度分布、破坏身份相关相位；每个查询块由“固定合成原型 + 帧间独立扰动”
生成 8 条 IN 路由 × 8 帧，按产品协议合并判决。合成未知只用于 Gate 3 预演，
真实陌生跳线仍需后续补采。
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
SESSIONS = ("12-01", "11-18", "11-19", "12-04")
TEST_SESSIONS = ("11-18", "11-19", "12-04")
N_FRAMES = 8
MIN_ROUTES = 4
SYNTH_IDS = 4
SYNTH_BATCHES = 64
SYNTH_NOISE = 0.35
SYNTH_WINDOWS_PER_FRAME = 2
SEED = 20261208


def load_model():
    with open(MODEL, encoding="utf-8") as f:
        model = json.load(f)
    patches = int(model["patches"])
    points = int(model["patch_points"])
    protos = []
    for text in model["prototypes"]:
        raw = base64.b64decode(text)
        p = np.frombuffer(raw, dtype="<f4").astype(np.float64).reshape(patches, points)
        protos.append(p)
    return model, np.stack(protos)


def route_blocks(data, seg, n):
    """按 (round, out, chunk) 聚合，值为 {in: 路由块 patch}。"""
    q = data["0"][seg]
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
            p = q["patch"][rr].mean(0)
            p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
            blocks.setdefault((rd, oc, ci), {})[ic] = p
    return blocks


def score_block(p, protos):
    cos = np.einsum("pk,ipk->ip", p, protos)
    return np.median(cos, axis=1)


def evaluate_blocks(blocks, protos, theta):
    rows = []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        if len(routes) < MIN_ROUTES:
            continue
        scores = [score_block(p, protos) for _, p in sorted(routes.items())]
        merged = np.median(np.stack(scores), axis=0)
        true = oc - 1
        best = int(np.argmax(merged))
        rows.append({
            "round": int(rd), "out": int(oc), "chunk": int(ci),
            "routes": int(len(routes)), "true": int(true), "best": best,
            "genuine": float(merged[true]),
            "impostor_max": float(np.max(np.delete(merged, true))),
            "best_score": float(merged[best]),
        })
    return rows


def evaluate_routes(blocks, protos, theta):
    rows = []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        for ic, p in sorted(routes.items()):
            s = score_block(p, protos)
            true = oc - 1
            best = int(np.argmax(s))
            rows.append({
                "round": int(rd), "out": int(oc), "in": int(ic), "chunk": int(ci),
                "true": int(true), "best": best,
                "genuine": float(s[true]),
                "impostor_max": float(np.max(np.delete(s, true))),
                "best_score": float(s[best]),
            })
    return rows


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
    mis = int(np.sum([(r["best_score"] >= theta) and (r["best"] != r["true"]) for r in rows]))
    gen = np.array([r["genuine"] for r in rows])
    imp = np.array([r["impostor_max"] for r in rows])
    return {
        "n": int(n), "theta": float(theta),
        "rank1": rank1,
        "fnir": float(fn / n), "fmr": float(fm / n), "misid": float(mis / n),
        "fnir_count": int(fn), "fmr_count": int(fm), "misid_count": int(mis),
        "genuine_median": float(np.median(gen)),
        "genuine_p5": float(np.percentile(gen, 5)),
        "impostor_median": float(np.median(imp)),
        "impostor_p95": float(np.percentile(imp, 95)),
        "fnir_wilson95": wilson(fn, n),
        "fmr_wilson95": wilson(fm, n),
    }


def phase_randomize(x, rng):
    spectrum = np.fft.rfft(x)
    phi = rng.uniform(0.0, 2.0 * np.pi, len(spectrum))
    phi[0] = 0.0
    if len(x) % 2 == 0:
        phi[-1] = 0.0
    y = np.fft.irfft(spectrum * np.exp(1j * phi), n=len(x))
    y = y - y.mean()
    sd = y.std()
    return y / sd if sd > 1e-12 else y


def synthetic_prototypes(data, count, seed):
    """从 12-01 供体均值 patch 生成 count 个稳定合成身份。"""
    rng = np.random.default_rng(seed)
    q = data["0"]["OUT"]
    donor_ids = [1, 3, 5, 7][:count]
    syn, used = [], []
    for j in donor_ids:
        p = q["patch"][q["out"] == j].mean(0)
        p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
        s = np.stack([phase_randomize(p[k], rng) for k in range(p.shape[0])])
        s = s / (np.linalg.norm(s, axis=1, keepdims=True) + 1e-12)
        syn.append(s)
        used.append(int(j))
    return syn, used


def synthetic_route_block(proto, rng, noise, frames, windows):
    acc = np.zeros_like(proto)
    for _ in range(frames * windows):
        p = proto + noise * rng.standard_normal(proto.shape)
        p = p - p.mean(axis=1, keepdims=True)
        p = p / (np.std(p, axis=1, keepdims=True) + 1e-12)
        acc += p
    p = acc / (frames * windows)
    return p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)


def synthetic_open_set(protos, protos_reg, theta):
    rng = np.random.default_rng(SEED + 1)
    per_id = []
    rows = []
    proto_gap = []
    for u, proto in enumerate(protos):
        s = score_block(proto, protos_reg)
        proto_gap.append({
            "synthetic_id": "U-%02d" % (u + 1),
            "max_cosine_to_registered": float(np.max(s)),
            "best_registered": int(np.argmax(s)),
        })
        accepted = 0
        scores = []
        for _ in range(SYNTH_BATCHES):
            routes = [synthetic_route_block(proto, rng, SYNTH_NOISE,
                                            N_FRAMES, SYNTH_WINDOWS_PER_FRAME)
                      for _ in range(8)]
            merged = np.median(np.stack([score_block(p, protos_reg) for p in routes]), axis=0)
            best = float(np.max(merged))
            accepted += int(best >= theta)
            scores.append(best)
            rows.append({"best_score": best, "accepted": bool(best >= theta)})
        per_id.append({
            "synthetic_id": "U-%02d" % (u + 1),
            "batches": SYNTH_BATCHES,
            "accepted": int(accepted),
            "accept_rate": float(accepted / SYNTH_BATCHES),
            "max_score_median": float(np.median(scores)),
            "max_score_p95": float(np.percentile(scores, 95)),
        })
    n = len(rows)
    k = int(np.sum([r["accepted"] for r in rows]))
    return {
        "method": "phase-randomized surrogate of 12-01 donor mean patch; "
                  "stable synthetic prototype + per-frame Gaussian perturbation",
        "synthetic_ids": len(protos),
        "batches_per_id": SYNTH_BATCHES,
        "noise_sigma": SYNTH_NOISE,
        "windows_per_frame": SYNTH_WINDOWS_PER_FRAME,
        "n": int(n),
        "fmr": float(k / n) if n else 0.0,
        "fmr_count": int(k),
        "fmr_wilson95": wilson(k, n),
        "per_id": per_id,
        "prototype_gap": proto_gap,
        "note": "仿真未知仅用于 Gate 3 预演；真实未注册跳线需后续补采复核",
    }


def main():
    model, protos = load_model()
    theta = float(model["threshold"])
    print("model", model["version"], "theta", theta)

    data = {s: W.load_session(s) for s in SESSIONS}
    print("sessions loaded:", ", ".join(SESSIONS))

    result = {
        "protocol": "same-OUT 8 IN routes, N=8 frames, all 0% windows, "
                    "route patch mean -> cosine -> patch median -> route median",
        "model": model["version"],
        "theta": theta,
        "sessions": {
            "11-18": W.SESS["11-18"][0],
            "11-19": W.SESS["11-19"][0],
            "12-04": W.SESS["12-04"][0],
        },
        "gate2_replug": {},
        "per_route": {},
        "gate3_fnir_real": {},
        "gate3_open_set_synthetic": None,
    }

    all_test_rows = []
    for s in TEST_SESSIONS:
        blocks = route_blocks(data[s], "OUT", N_FRAMES)
        rows = evaluate_blocks(blocks, protos, theta)
        result["gate2_replug"][s] = summarize(rows, theta)
        result["per_route"][s] = summarize(evaluate_routes(blocks, protos, theta), theta)
        all_test_rows.extend(rows)

    g18 = result["gate2_replug"]["11-18"]
    g19 = result["gate2_replug"]["11-19"]
    result["gate2_replug"]["decline"] = {
        "rank1_abs": float(g18["rank1"] - g19["rank1"]),
        "genuine_median_rel": float(1.0 - g19["genuine_median"] / g18["genuine_median"]),
        "criterion": "rank1 下降 <=20%，同源中位下降 <=20%",
    }

    result["gate3_fnir_real"] = summarize(all_test_rows, theta)
    result["gate3_fnir_real"]["sessions"] = list(TEST_SESSIONS)

    syn, donors = synthetic_prototypes(data["12-01"], SYNTH_IDS, SEED)
    result["gate3_open_set_synthetic"] = synthetic_open_set(syn, protos, theta)
    result["gate3_open_set_synthetic"]["donors"] = donors

    path = os.path.join(OUTDIR, "gate3_open_set_20261208.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("Gate 2 重插复核（产品判决单元：同 OUT 合并 8 条 IN 路由）")
    for s in TEST_SESSIONS:
        v = result["gate2_replug"][s]
        line("  %-5s n=%2d rank1 %.3f FNIR %.3f FMR %.3f 同源中位 %.4f"
             % (s, v["n"], v["rank1"], v["fnir"], v["fmr"], v["genuine_median"]))
    d = result["gate2_replug"]["decline"]
    line("  11-18 -> 11-19（重插）rank1 下降 %.3f，同源中位下降 %.1f%%；判据 <=20%%"
         % (d["rank1_abs"], d["genuine_median_rel"] * 100))

    line("")
    line("Gate 3 FNIR（真实注册跳线，%s 合并）" % "/".join(TEST_SESSIONS))
    v = result["gate3_fnir_real"]
    line("  n=%d FNIR %.3f (%d/%d) Wilson %.1f~%.1f%%"
         % (v["n"], v["fnir"], v["fnir_count"], v["n"],
            v["fnir_wilson95"][0] * 100, v["fnir_wilson95"][1] * 100))

    line("")
    line("Gate 3 开集（4 根仿真未注册跳线，%d 块/根）" % SYNTH_BATCHES)
    v = result["gate3_open_set_synthetic"]
    line("  n=%d FMR %.4f (%d/%d) Wilson %.2f~%.2f%%"
         % (v["n"], v["fmr"], v["fmr_count"], v["n"],
            v["fmr_wilson95"][0] * 100, v["fmr_wilson95"][1] * 100))
    for p in v["per_id"]:
        line("  %s accepted %d/%d, max-score median %.4f"
             % (p["synthetic_id"], p["accepted"], p["batches"], p["max_score_median"]))
    for g in v["prototype_gap"]:
        line("  %s 原型对注册集最大余弦 %.4f（theta %.4f）"
             % (g["synthetic_id"], g["max_cosine_to_registered"], theta))

    line("")
    line("per-route 对照（仅用于和 L3 单路由口径核对）")
    for s in TEST_SESSIONS:
        v = result["per_route"][s]
        line("  %-5s n=%3d rank1 %.3f FNIR %.3f FMR %.3f"
             % (s, v["n"], v["rank1"], v["fnir"], v["fmr"]))

    with open(os.path.join(OUTDIR, "gate3_open_set_20261208.log"), "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
