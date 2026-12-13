# -*- coding: utf-8 -*-
"""窗口长度对照：2048 点 vs 1024 点（单窗 / 两窗覆盖），raw full / raw patch。"""
from __future__ import annotations

import json
import os
import time

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
CAP = os.path.join(PROJECT, "devices", "yinxun2", "capture")
CAL = json.load(open(os.path.join(PROJECT, "products", "detection", "config",
                                  "yinxun2_reference_calibration.json"), encoding="utf-8"))
A, B, PITCH = CAL["axis"]["a"], CAL["axis"]["b_m"], CAL["yin_pitch_m"]
GUARD, PL = 0.005, 256
ANCHOR = {"P3": (3.3, 3.6), "P4": (5.4, 5.68), "P7": (9.75, 10.55), "P8": (10.8, 12.75)}
SPAN = {"S2": (1.9, 2.3), "OUT": (0.9, 2.3)}
IDS = np.arange(1, 9)
SESS = {
    "11-18": ("jumpers_C01U_C08U_4r_20261118_141110", ["round_0001", "round_0002", "round_0003", "round_0004"]),
    "11-19": ("jumpers_C01U_C08U_rep_4r_20261119_091246", ["round_0001", "round_0002", "round_0003", "round_0004"]),
    "12-01": ("jumpers_C01_08_L01_08_4r_20261201_140238", ["r1", "r2", "r3", "r4"]),
    "12-04": ("jumpers_C01_08_L01_08_1r_20261204_141339", [""]),
}
VARIANTS = ("2048", "1024x1", "1024x2")


def native(ref):
    return A * ref + B


def maxw(v, lo, hi):
    i0, i1 = max(0, int(lo / PITCH)), min(len(v) - 1, int(hi / PITCH))
    return (i0 + int(np.argmax(v[i0:i1 + 1]))) * PITCH


def prep(x):
    w = 4
    pad = np.pad(x, (w // 2, w // 2), mode="edge")
    sm = np.convolve(pad, np.ones(w) / w, mode="valid")[:len(x)]
    r = x - sm
    return (r - r.mean()) / (r.std() + 1e-12)


def patch_n(x, k):
    p = x.reshape(k, PL)
    p = p - p.mean(1, keepdims=True)
    return p / (p.std(1, keepdims=True) + 1e-12)


def load_session(name):
    d, rounds = SESS[name]
    root = os.path.join(CAP, d)
    out = {v: {"S2": {"full": [], "patch": [], "round": [], "in": [], "out": [], "frame": []},
               "OUT": {"full": [], "patch": [], "round": [], "in": [], "out": [], "frame": []}}
           for v in VARIANTS}
    for ri, rn in enumerate(rounds, 1):
        rd = os.path.join(root, rn) if rn else root
        if not os.path.isdir(rd):
            continue
        for route in sorted(os.listdir(rd)):
            pth = os.path.join(rd, route)
            if not os.path.isdir(pth) or not route.startswith("in"):
                continue
            ic, oc = int(route[2:4]), int(route[8:10])
            for fn in sorted(os.listdir(pth)):
                if not fn.startswith("frame_"):
                    continue
                fr = int(fn[6:9])
                v = np.fromfile(os.path.join(pth, fn), dtype="<f8")
                for seg, an, nr, ident in (("S2", "P4", "P3", ic), ("OUT", "P8", "P7", oc)):
                    ap = maxw(v, native(ANCHOR[an][0]), native(ANCHOR[an][1]))
                    np_ = maxw(v, native(ANCHOR[nr][0]), native(ANCHOR[nr][1]))
                    if not (SPAN["S2" if an == "P4" else "OUT"][0] <= (ap - np_) / A
                            <= SPAN["S2" if an == "P4" else "OUT"][1]):
                        continue
                    end_idx = int(np.floor((ap - GUARD) / PITCH))
                    near_idx = int(np.ceil((np_ + GUARD) / PITCH))
                    # 2048
                    idx = end_idx - 2048
                    if idx >= near_idx:
                        w = prep(v[idx:idx + 2048])
                        out["2048"][seg]["full"].append(w.astype(np.float32))
                        out["2048"][seg]["patch"].append(patch_n(w, 8).astype(np.float32))
                        for k in ("round", "in", "out", "frame"):
                            out["2048"][seg][k].append({"round": ri, "in": ic, "out": oc, "frame": fr}[k])
                    # 1024 非重叠窗
                    wins, idx = [], end_idx - 1024
                    while idx >= near_idx:
                        wins.append(prep(v[idx:idx + 1024]))
                        idx -= 1024
                    if wins:
                        w1 = wins[0]
                        out["1024x1"][seg]["full"].append(w1.astype(np.float32))
                        out["1024x1"][seg]["patch"].append(patch_n(w1, 4).astype(np.float32))
                        for k in ("round", "in", "out", "frame"):
                            out["1024x1"][seg][k].append({"round": ri, "in": ic, "out": oc, "frame": fr}[k])
                        if len(wins) >= 2:
                            w2 = np.mean(wins[:2], axis=0)
                            p = np.concatenate([patch_n(wins[0], 4), patch_n(wins[1], 4)], axis=0)
                            out["1024x2"][seg]["full"].append(w2.astype(np.float32))
                            out["1024x2"][seg]["patch"].append(p.astype(np.float32))
                            for k in ("round", "in", "out", "frame"):
                                out["1024x2"][seg][k].append({"round": ri, "in": ic, "out": oc, "frame": fr}[k])
    for v in VARIANTS:
        for seg in ("S2", "OUT"):
            for k in ("full", "patch", "round", "in", "out", "frame"):
                out[v][seg][k] = np.array(out[v][seg][k])
    return out


def eval_pair(reg, qry, v, seg, n):
    idkey = "in" if seg == "S2" else "out"
    R, Q = reg[v][seg], qry[v][seg]
    Pf = np.stack([T.unit(R["full"][R[idkey] == i].mean(0)) for i in IDS])
    Pp = np.stack([np.stack([T.unit(R["patch"][R[idkey] == i, k].mean(0))
                             for k in range(R["patch"].shape[1])]) for i in IDS])
    rk = np.stack([Q["round"], Q["in"], Q["out"]], axis=1)
    _, inv = np.unique(rk, axis=0, return_inverse=True)
    groups = {}
    for row, g in enumerate(inv):
        groups.setdefault(int(g), []).append(row)
    sf, sp, ys = [], [], []
    for g, rows in groups.items():
        rows.sort(key=lambda r: Q["frame"][r])
        for s in range(0, len(rows) - n + 1, n):
            rr = rows[s:s + n]
            f = Q["full"][rr].mean(0)
            f = f / (np.linalg.norm(f) + 1e-12)
            sf.append(f @ Pf.T)
            p = Q["patch"][rr].mean(0)
            p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
            sp.append(np.stack([np.median([p[k] @ Pp[i][k] for k in range(len(p))]) for i in range(8)]))
            ys.append(int(np.bincount(Q[idkey][rr]).argmax()))
    y = np.array(ys)
    pos = y - 1
    out = {}
    for name, S in (("full", np.stack(sf)), ("patch", np.stack(sp))):
        corr = IDS[S.argmax(1)] == y
        gen = S[np.arange(len(y)), pos]
        imp = S.copy(); imp[np.arange(len(y)), pos] = -2
        auc, _ = T.cn.auc_eer(gen, imp.max(1))
        out[name] = {"rank1": float(corr.mean()), "auc": float(auc), "blocks": int(len(y))}
    return out


def main():
    torch = __import__("torch"); torch.set_num_threads(8)
    data = {}
    t0 = time.time()
    for s in SESS:
        print("load", s)
        data[s] = load_session(s)
    print("loaded %.1f s" % (time.time() - t0))
    out = {}
    for a, b in (("12-01", "12-04"), ("11-18", "11-19"), ("12-01", "11-18")):
        for v in VARIANTS:
            for n in (4, 8):
                for seg in ("S2", "OUT"):
                    r = eval_pair(data[a], data[b], v, seg, n)
                    out["%s→%s_%s_%s_N%d" % (a, b, v, seg, n)] = r
                    print("%s→%s %-7s %s N%d full %.3f patch %.3f"
                          % (a, b, v, seg, n, r["full"]["rank1"], r["patch"]["rank1"]))
    with open(os.path.join(PROJECT, "CNN", "runs", "jumper_puf", "window_length_20261206.json"),
              "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    import sys
    sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
    import train16_joint as T
    main()
