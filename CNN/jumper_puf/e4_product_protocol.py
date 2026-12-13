# -*- coding: utf-8 -*-
"""L3：按产品协议重跑 E4 阈值标定。

产品协议（与 C# 对齐）：
  每路由保留 N=4~8 帧；每帧 0% 不重叠 2048 窗（1~N 个）；跨该块所有窗平均 patch；
  逐 patch 余弦 → 8 patch 中位数 → 多 IN 路由中位数。
  标定：12-01 留一路由，theta 只在标定集选择；测试：11-18/11-19/12-04。
"""
from __future__ import annotations

import json
import os
import sys

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
import window_overlap_eval as W

IDS = W.IDS
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
SESS = ("12-01", "11-18", "11-19", "12-04")


def unit(x):
    return x / (np.linalg.norm(x) + 1e-12)


def idkey(seg):
    return "in" if seg == "S2" else "out"


def frame_blocks(d, seg, n, rounds=None, routes=None):
    Q = d["0"][seg]
    key = idkey(seg)
    mask = np.ones(len(Q["frame"]), dtype=bool)
    if rounds is not None:
        mask &= np.isin(Q["round"], rounds)
    if routes is not None:
        allow = set(routes)
        mask &= np.array([(int(a), int(b)) in allow for a, b in zip(Q["in"], Q["out"])])
    idxs = np.where(mask)[0]
    groups = {}
    for r in idxs:
        groups.setdefault((int(Q["round"][r]), int(Q["in"][r]), int(Q["out"][r])), []).append(int(r))
    F, P, Y, R, I, O = [], [], [], [], [], []
    for (rd, ic, oc), rows in groups.items():
        rows.sort(key=lambda r: Q["frame"][r])
        frames = sorted(set(int(Q["frame"][r]) for r in rows))
        for s in range(0, len(frames) - n + 1, n):
            chunk = set(frames[s:s + n])
            rr = [r for r in rows if int(Q["frame"][r]) in chunk]
            f = Q["full"][rr].mean(0)
            F.append(unit(f).astype(np.float32))
            p = Q["patch"][rr].mean(0)
            P.append((p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)).astype(np.float32))
            Y.append(int(np.bincount(Q[key][rr]).argmax()))
            R.append(rd); I.append(ic); O.append(oc)
    return np.stack(F), np.stack(P), np.array(Y), np.array(R), np.array(I), np.array(O)


def sums(d, seg):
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


def protos(sf, cf, sp):
    Pf = np.stack([unit(sf[i] / max(cf[i], 1)) for i in IDS])
    Pp = np.stack([np.stack([unit(sp[i][k] / max(cf[i], 1)) for k in range(W.K)]) for i in IDS])
    return Pf, Pp


def score(P, F, Pf, Pp):
    Sf = F @ Pf.T
    Sp = np.stack([np.stack([np.median([P[b, k] @ Pp[i][k] for k in range(W.K)])
                             for i in range(8)]) for b in range(len(P))])
    return Sf, Sp


def gen_imp(S, Y):
    gen = S[np.arange(len(Y)), Y - 1]
    imp = S.copy(); imp[np.arange(len(Y)), Y - 1] = -2
    return gen, imp.max(1)


def wilson(k, n, z=1.96):
    if n <= 0:
        return [0.0, 0.0]
    p = k / n
    den = 1 + z * z / n
    c = (p + z * z / (2 * n)) / den
    h = z * np.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / den
    return [float(max(0, c - h)), float(min(1, c + h))]


def evaluate(S, Y, theta):
    top = IDS[S.argmax(1)]
    mx = S.max(1)
    accept = mx >= theta
    gen, imp = gen_imp(S, Y)
    n = len(Y)
    fn = int(np.sum(gen < theta)); fm = int(np.sum(imp >= theta))
    return {
        "n": int(n), "theta": float(theta),
        "rank1": float(np.mean(top == Y)),
        "recognition": float(np.mean(accept & (top == Y))),
        "fnir": float(fn / n), "fmr": float(fm / n),
        "misid": float(np.mean(accept & (top != Y))),
        "fnir_wilson95": wilson(fn, n), "fmr_wilson95": wilson(fm, n),
    }


def run(d12, test, seg, method, n):
    sf, cf, sp = sums(d12, seg)
    Pf, Pp = protos(sf, cf, sp)

    cal = []
    for route in sorted(set(zip(d12["0"][seg]["in"].tolist(), d12["0"][seg]["out"].tolist()))):
        rsf, rcf, rsp = route_sums(d12, seg, route)
        rPf, rPp = protos({i: sf[i] - rsf[i] for i in IDS},
                          {i: cf[i] - rcf[i] for i in IDS},
                          {i: sp[i] - rsp[i] for i in IDS})
        F, P, Y, _, _, _ = frame_blocks(d12, seg, n, routes=[route])
        Sf, Sp = score(P, F, rPf, rPp)
        cal.append((Sf if method == "full" else Sp, Y))
    Scal = np.concatenate([c[0] for c in cal], axis=0)
    Ycal = np.concatenate([c[1] for c in cal], axis=0)
    gen_c, imp_c = gen_imp(Scal, Ycal)
    t_gen = float(np.percentile(gen_c, 5))
    t_imp = float(np.percentile(imp_c, 99))

    tests = {}
    for s in ("11-18", "11-19", "12-04"):
        F, P, Y, _, _, _ = frame_blocks(test[s], seg, n)
        Sf, Sp = score(P, F, Pf, Pp)
        tests[s] = (Sf if method == "full" else Sp, Y)

    lo, hi = min(t_imp, t_gen), max(t_imp, t_gen)
    best = None
    for theta in np.linspace(lo, hi, 201):
        ev = evaluate(Scal, Ycal, float(theta))
        ok = ev["fmr"] <= 0.01 and ev["fnir"] <= 0.05
        key = (0 if ok else 1, ev["fnir"] + ev["fmr"], float(theta))
        if best is None or key < best[0]:
            best = (key, float(theta), ok)
    _, theta, ok = best
    ev = {s: evaluate(S, Y, theta) for s, (S, Y) in tests.items()}
    return {
        "seg": seg, "method": method, "N": n,
        "theta": theta, "gamma_ok": bool(ok),
        "calibration_n": int(len(Ycal)),
        "calibration": {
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
        for n in (4, 8):
            for method in ("patch", "full"):
                key = "%s_%s_N%d" % (seg, method, n)
                r = run(d["12-01"], d, seg, method, n)
                out[key] = r
                print("\n%s theta=%.4f ok=%s cal_n=%d" % (key, r["theta"], r["gamma_ok"], r["calibration_n"]))
                for s, v in r["test"].items():
                    print("  %-6s n=%3d rank1 %.3f FMR %.3f FNIR %.3f misID %.3f  Wilson FMR %.1f~%.1f%% FNIR %.1f~%.1f%%"
                          % (s, v["n"], v["rank1"], v["fmr"], v["fnir"], v["misid"],
                             v["fmr_wilson95"][0] * 100, v["fmr_wilson95"][1] * 100,
                             v["fnir_wilson95"][0] * 100, v["fnir_wilson95"][1] * 100))
    with open(os.path.join(OUT, "e4_product_protocol_20261208.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
