# -*- coding: utf-8 -*-
"""E4：γ 阈值 + FMR/FNIR + bootstrap 样本量（raw full / raw patch）。

协议：
  注册：12-01 全部窗口（最终原型）
  标定：12-01 留一路由（leave-one-route-out），只用注册集
  测试：11-18（跨域未重插）、11-19（跨域+重插）、12-04（同域未重插）
  阈值：t = γ·p5(genuine) + (1-γ)·p99(impostor_max)，γ∈[0,1]
  目标：FMR ≤1%、FNIR ≤5%；bootstrap 95% CI 宽度
"""
from __future__ import annotations

import json
import os
import sys

import numpy as np

sys.path.insert(0, r"C:\Mycode\GM-OFDR\CNN\jumper_puf")
import window_overlap_eval as W
import train16_joint as T

W.T = T
K = W.K
IDS = W.IDS
OUT = os.path.join(T.PROJECT, "CNN", "runs", "jumper_puf")
SESS = ("12-01", "11-18", "11-19", "12-04")


def unit(x):
    return x / (np.linalg.norm(x) + 1e-12)


def idkey(seg):
    return "in" if seg == "S2" else "out"


def route_list(d, seg):
    Q = d["0"][seg]
    return sorted(set(zip(Q["in"].tolist(), Q["out"].tolist())))


def total_sums(d, seg):
    Q = d["0"][seg]
    y = Q[idkey(seg)]
    sf, cf, sp = {}, {}, {}
    for i in IDS:
        m = y == i
        sf[i] = Q["full"][m].sum(0)
        cf[i] = int(m.sum())
        sp[i] = Q["patch"][m].sum(0)
    return sf, cf, sp


def route_sums(d, seg, route):
    Q = d["0"][seg]
    y = Q[idkey(seg)]
    i, o = route
    m = (Q["in"] == i) & (Q["out"] == o)
    sf, cf, sp = {}, {}, {}
    for k in IDS:
        mm = m & (y == k)
        sf[k] = Q["full"][mm].sum(0)
        cf[k] = int(mm.sum())
        sp[k] = Q["patch"][mm].sum(0)
    return sf, cf, sp


def protos_from_sums(sf, cf, sp):
    Pf = np.stack([unit(sf[i] / max(cf[i], 1)) for i in IDS])
    Pp = np.stack([np.stack([unit(sp[i][k] / max(cf[i], 1)) for k in range(K)]) for i in IDS])
    return Pf, Pp


def blocks_for(d, seg, n, routes=None):
    Q = d["0"][seg]
    key = idkey(seg)
    if routes is not None:
        allow = set(routes)
        mask = np.array([(int(a), int(b)) in allow for a, b in zip(Q["in"], Q["out"])])
    else:
        mask = np.ones(len(Q["full"]), dtype=bool)
    idxs = np.where(mask)[0]
    rk = np.stack([Q["round"][idxs], Q["in"][idxs], Q["out"][idxs]], axis=1)
    _, inv = np.unique(rk, axis=0, return_inverse=True)
    groups = {}
    for row, g in zip(idxs, inv):
        groups.setdefault(int(g), []).append(row)
    F, P, Y = [], [], []
    for g, rows in groups.items():
        rows.sort(key=lambda r: Q["frame"][r])
        for s in range(0, len(rows) - n + 1, n):
            rr = rows[s:s + n]
            f = Q["full"][rr].mean(0)
            F.append(unit(f).astype(np.float32))
            p = Q["patch"][rr].mean(0)
            P.append((p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)).astype(np.float32))
            Y.append(int(np.bincount(Q[key][rr]).argmax()))
    return np.stack(F), np.stack(P), np.array(Y)


def score(F, P, Pf, Pp):
    Sf = F @ Pf.T
    Sp = np.stack([np.stack([np.median([P[b, k] @ Pp[i][k] for k in range(K)])
                             for i in range(8)]) for b in range(len(P))])
    return Sf, Sp


def gen_imp(S, Y):
    gen = S[np.arange(len(Y)), Y - 1]
    imp = S.copy()
    imp[np.arange(len(Y)), Y - 1] = -2
    return gen, imp.max(1)


def wilson(k, n, z=1.96):
    if n <= 0:
        return [0.0, 0.0]
    p = k / n
    den = 1 + z * z / n
    center = (p + z * z / (2 * n)) / den
    half = z * np.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / den
    return [float(max(0.0, center - half)), float(min(1.0, center + half))]


def evaluate(S, Y, theta):
    top = IDS[S.argmax(1)]
    mx = S.max(1)
    accept = mx >= theta
    gen, imp = gen_imp(S, Y)
    n = len(Y)
    fn = int(np.sum(gen < theta))
    fm = int(np.sum(imp >= theta))
    return {
        "n": int(n),
        "theta": float(theta),
        "rank1": float(np.mean(top == Y)),
        "recognition": float(np.mean(accept & (top == Y))),
        "fnir": float(fn / n),
        "fmr": float(fm / n),
        "misid": float(np.mean(accept & (top != Y))),
        "gen_med": float(np.median(gen)),
        "imp_med": float(np.median(imp)),
        "fnir_wilson95": wilson(fn, n),
        "fmr_wilson95": wilson(fm, n),
    }


def bootstrap(S, Y, theta, b=2000, seed=20261207):
    rng = np.random.default_rng(seed)
    n = len(Y)
    gen, imp = gen_imp(S, Y)
    vals = []
    for _ in range(b):
        idx = rng.integers(0, n, n)
        vals.append((np.mean(gen[idx] < theta), np.mean(imp[idx] >= theta)))
    a = np.array(vals)
    return {
        "fnir_ci95": [float(np.percentile(a[:, 0], 2.5)), float(np.percentile(a[:, 0], 97.5))],
        "fmr_ci95": [float(np.percentile(a[:, 1], 2.5)), float(np.percentile(a[:, 1], 97.5))],
        "fnir_width_pp": float((np.percentile(a[:, 0], 97.5) - np.percentile(a[:, 0], 2.5)) * 100),
        "fmr_width_pp": float((np.percentile(a[:, 1], 97.5) - np.percentile(a[:, 1], 2.5)) * 100),
    }


def run_method(d12, test, seg, method, n):
    # 最终原型（全部 12-01）
    sf, cf, sp = total_sums(d12, seg)
    Pf, Pp = protos_from_sums(sf, cf, sp)
    # 留一路由标定
    scal_f, scal_p, ycal = [], [], []
    for route in route_list(d12, seg):
        rsf, rcf, rsp = route_sums(d12, seg, route)
        rPf, rPp = protos_from_sums(
            {i: sf[i] - rsf[i] for i in IDS},
            {i: cf[i] - rcf[i] for i in IDS},
            {i: sp[i] - rsp[i] for i in IDS},
        )
        F, P, Y = blocks_for(d12, seg, n, routes=[route])
        Sf, Sp = score(F, P, rPf, rPp)
        S = Sf if method == "full" else Sp
        scal_f.append(Sf); scal_p.append(Sp); ycal.append(Y)
    Scal = np.concatenate(scal_f if method == "full" else scal_p, axis=0)
    Ycal = np.concatenate(ycal, axis=0)
    gen_c, imp_c = gen_imp(Scal, Ycal)
    t_gen = float(np.percentile(gen_c, 5))
    t_imp = float(np.percentile(imp_c, 99))

    tests = {}
    for s in ("11-18", "11-19", "12-04"):
        F, P, Y = blocks_for(test[s], seg, n)
        Sf, Sp = score(F, P, Pf, Pp)
        tests[s] = (Sf if method == "full" else Sp, Y)

    # 只使用标定集选择 theta：优先满足 FMR<=1%、FNIR<=5%，再取最低阈值（最少误拒）
    lo, hi = min(t_imp, t_gen), max(t_imp, t_gen)
    best = None
    for theta in np.linspace(lo, hi, 101):
        ev_cal = evaluate(Scal, Ycal, float(theta))
        feasible = ev_cal["fmr"] <= 0.01 and ev_cal["fnir"] <= 0.05
        key = (0 if feasible else 1, ev_cal["fnir"] + ev_cal["fmr"], float(theta))
        if best is None or key < best[0]:
            best = (key, float(theta), feasible)
    _, theta, ok = best
    gamma = 0.0 if abs(t_gen - t_imp) < 1e-12 else (theta - t_imp) / (t_gen - t_imp)
    ev = {s: evaluate(S, Y, theta) for s, (S, Y) in tests.items()}
    for s in ev:
        ev[s]["bootstrap"] = bootstrap(tests[s][0], tests[s][1], theta)
    return {
        "registration": "12-01 all",
        "calibration": "12-01 leave-one-route-out",
        "target": "FMR<=1%, FNIR<=5%",
        "method": method, "N": n, "seg": seg,
        "gamma": gamma, "theta": theta,
        "gamma_ok": bool(ok),
        "t_gen_p5": t_gen, "t_imp_p99": t_imp,
        "calibration": {
            "n": int(len(Ycal)),
            "gen_p5": t_gen, "gen_med": float(np.median(gen_c)),
            "imp_p99": t_imp, "imp_med": float(np.median(imp_c)),
            "fnir": float(np.mean(gen_c < theta)),
            "fmr": float(np.mean(imp_c >= theta)),
        },
        "test": ev,
    }


def main():
    torch = __import__("torch"); torch.set_num_threads(8)
    d = {s: W.load_session(s) for s in SESS}
    out = {}
    for seg in ("OUT", "S2"):
        for method in ("full", "patch"):
            for n in (1, 4, 8):
                key = "%s_%s_N%d" % (seg, method, n)
                r = run_method(d["12-01"], d, seg, method, n)
                out[key] = r
                print("\n%s gamma=%.2f theta=%.4f ok=%s" % (key, r["gamma"], r["theta"], r["gamma_ok"]))
                for s, v in r["test"].items():
                    print("  %-6s n=%3d rank1 %.3f FMR %.3f FNIR %.3f misID %.3f  Wilson FMR %.1f~%.1f%% FNIR %.1f~%.1f%%  CIw(FMR) %.1fpp CIw(FNIR) %.1fpp"
                          % (s, v["n"], v["rank1"], v["fmr"], v["fnir"], v["misid"],
                             v["fmr_wilson95"][0] * 100, v["fmr_wilson95"][1] * 100,
                             v["fnir_wilson95"][0] * 100, v["fnir_wilson95"][1] * 100,
                             v["bootstrap"]["fmr_width_pp"], v["bootstrap"]["fnir_width_pp"]))
    with open(os.path.join(OUT, "e4_threshold_20261207.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
