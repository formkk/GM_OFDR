# -*- coding: utf-8 -*-
"""E2：条件模板（schema v2）对比全局模板。

协议与产品判决单元一致：同一 OUT 合并 8 条 IN 路由；每条路由 N=8 帧、
每帧全部 0% 不重叠 2048 窗；路由内跨窗平均 patch -> 逐 patch 余弦 ->
8 patch 中位数 -> 8 路由逐身份中位数。

对比：
  global：v1 全局原型；
  cond  ：v2 按 `in:<n>` 条件原型，逐身份命中条件、否则回退全局。
测试：11-18（跨天未重插）、11-19（跨天+重插）、12-04（同域未重插）。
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
MODEL_V1 = os.path.join(PROJECT, "products", "detection", "config", "puf_apc_raw_v1.json")
MODEL_V2 = os.path.join(PROJECT, "CNN", "runs", "jumper_puf",
                        "puf_apc_raw_v2_conditions_20261208.json")
SESSIONS = ("11-18", "11-19", "12-04")
N_FRAMES = 8
THETA_DEFAULT = 0.11230240419507026


def decode_model(path):
    with open(path, encoding="utf-8") as f:
        model = json.load(f)
    patches = int(model["patches"])
    points = int(model["patch_points"])
    ids = list(model["ids"])

    def decode(text):
        raw = base64.b64decode(text)
        return np.frombuffer(raw, dtype="<f4").astype(np.float64).reshape(patches, points)

    global_stack = np.stack([decode(text) for text in model["prototypes"]])
    conditions = {}
    for key, entry in model.get("conditions", {}).items():
        by_id = {}
        for identity, text in zip(entry["ids"], entry["prototypes"]):
            by_id[identity] = decode(text)
        conditions[key] = by_id
    return model, ids, global_stack, conditions


def condition_stack(global_stack, by_id, ids):
    stack = global_stack.copy()
    if by_id:
        for j, identity in enumerate(ids):
            if identity in by_id:
                stack[j] = by_id[identity]
    return stack


def route_blocks(data, seg, n):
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


def score_block(p, stack):
    cos = np.einsum("pk,ipk->ip", p, stack)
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
        "genuine_p10": float(np.percentile(gen, 10)),
        "impostor_median": float(np.median(imp)),
        "impostor_p95": float(np.percentile(imp, 95)),
        "fnir_wilson95": wilson(fn, n),
        "fmr_wilson95": wilson(fm, n),
    }


def evaluate(blocks, ids, stack_for_route, route_limit=None):
    rows, route_rows = [], []
    for (rd, oc, ci), routes in sorted(blocks.items()):
        items = sorted(routes.items())
        if route_limit is not None:
            items = items[:route_limit]
            if len(items) < route_limit:
                continue
        elif len(items) < 4:
            continue
        scores = []
        for ic, p in items:
            stack = stack_for_route(ic)
            s = score_block(p, stack)
            scores.append(s)
            true = oc - 1
            best = int(np.argmax(s))
            route_rows.append({
                "round": rd, "out": oc, "in": ic, "chunk": ci,
                "true": true, "best": best,
                "genuine": float(s[true]),
                "impostor_max": float(np.max(np.delete(s, true))),
                "best_score": float(s[best]),
            })
        merged = np.median(np.stack(scores), axis=0)
        true = oc - 1
        best = int(np.argmax(merged))
        rows.append({
            "round": rd, "out": oc, "chunk": ci,
            "true": true, "best": best,
            "genuine": float(merged[true]),
            "impostor_max": float(np.max(np.delete(merged, true))),
            "best_score": float(merged[best]),
        })
    return rows, route_rows


def main():
    _, ids, global_stack, conditions = decode_model(MODEL_V2)
    v1_model, _, v1_stack, _ = decode_model(MODEL_V1)
    theta = float(v1_model.get("threshold", THETA_DEFAULT))
    cond_stacks = {key: condition_stack(global_stack, by_id, ids)
                   for key, by_id in conditions.items()}
    print("theta", theta, "conditions", len(cond_stacks), "ids", len(ids))

    data = {s: W.load_session(s) for s in SESSIONS}
    blocks = {s: route_blocks(data[s], "OUT", N_FRAMES) for s in SESSIONS}
    print("sessions loaded:", ", ".join(SESSIONS))

    global_diff = float(np.max(np.abs(v1_stack - global_stack)))
    result = {
        "protocol": "same-OUT 8 IN routes, N=8 frames, all 0% windows; "
                    "global v1 vs condition v2 (in:<n>, per-identity fallback)",
        "theta": theta,
        "model_v1": os.path.basename(MODEL_V1),
        "model_v2": os.path.basename(MODEL_V2),
        "global_prototype_max_abs_diff": global_diff,
        "global": {},
        "cond": {},
        "per_route": {"global": {}, "cond": {}},
        "subset": {},
    }

    # 全局模式统一用 v2 文件的全局原型，确保与条件模式的唯一差异是 conditions。
    for mode, stack_for_route in (
            ("global", lambda ic: global_stack),
            ("cond", lambda ic: cond_stacks.get("in:%d" % ic, global_stack))):
        for s in SESSIONS:
            rows, route_rows = evaluate(blocks[s], ids, stack_for_route)
            result[mode][s] = summarize(rows, theta)
            result["per_route"][mode][s] = summarize(route_rows, theta)

    for k in (1, 2, 4, 8):
        key = "cond_k%d" % k
        result["subset"][key] = {}
        for s in SESSIONS:
            rows, _ = evaluate(blocks[s], ids,
                               lambda ic: cond_stacks.get("in:%d" % ic, global_stack),
                               route_limit=k)
            result["subset"][key][s] = summarize(rows, theta)

    g19 = result["global"]["11-19"]
    c19 = result["cond"]["11-19"]
    result["e2"] = {
        "delta_rank1_11_19": c19["rank1"] - g19["rank1"],
        "delta_genuine_median_11_19": c19["genuine_median"] - g19["genuine_median"],
        "delta_genuine_p10_11_19": c19["genuine_p10"] - g19["genuine_p10"],
        "rank1_ge_099_all": bool(all(result["cond"][s]["rank1"] >= 0.99
                                     for s in SESSIONS)),
        "p10_gain_ge_003": bool(c19["genuine_p10"] - g19["genuine_p10"] >= 0.03),
    }
    result["e2"]["pass"] = bool(result["e2"]["rank1_ge_099_all"]
                                and result["e2"]["p10_gain_ge_003"])

    path = os.path.join(OUTDIR, "e2_condition_templates_20261208.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)

    log = []

    def line(text):
        log.append(text)
        print(text)

    line("")
    line("E2 条件模板 vs 全局模板（产品判决单元）")
    line("  %-6s %-6s %4s %7s %7s %7s %9s %9s" %
         ("session", "mode", "n", "rank1", "FNIR", "FMR", "gen_med", "gen_p10"))
    for s in SESSIONS:
        for mode in ("global", "cond"):
            v = result[mode][s]
            line("  %-6s %-6s %4d %7.3f %7.3f %7.3f %9.4f %9.4f" %
                 (s, mode, v["n"], v["rank1"], v["fnir"], v["fmr"],
                  v["genuine_median"], v["genuine_p10"]))
    e2 = result["e2"]
    line("")
    line("11-19 条件 vs 全局：rank1 %+.3f，同源中位 %+.4f，p10 %+.4f" %
         (e2["delta_rank1_11_19"], e2["delta_genuine_median_11_19"],
          e2["delta_genuine_p10_11_19"]))
    line("E2 判据：rank1>=0.99（三会话）%s；11-19 p10 提升>=0.03 %s；结论 %s" %
         (e2["rank1_ge_099_all"], e2["p10_gain_ge_003"], "PASS" if e2["pass"] else "FAIL"))

    line("")
    line("条件模式路由子集（前 k 条 IN 路由）")
    for k in (1, 2, 4, 8):
        v = result["subset"]["cond_k%d" % k]["11-19"]
        line("  k=%d n=%d rank1 %.3f FNIR %.3f FMR %.3f" %
             (k, v["n"], v["rank1"], v["fnir"], v["fmr"]))

    with open(os.path.join(OUTDIR, "e2_condition_templates_20261208.log"),
              "w", encoding="utf-8") as f:
        f.write("\n".join(log) + "\n")
    print("\nsaved", path)


if __name__ == "__main__":
    main()
