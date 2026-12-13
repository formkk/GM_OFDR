# -*- coding: utf-8 -*-
"""窗口重叠率对照：0% / 25% / 50% / 75%，raw full 与 raw patch。

做法：对每帧按最密网格（75% 重叠，步长 512 点）切窗，再按步长倍数抽取 0/25/50/75% 子集；
每帧先做窗口向量平均，再按 N=1/4/8 帧块查询。输出 window_overlap_20261206.json。
"""

from __future__ import annotations

import csv
import json
import os
import time

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
CAP = os.path.join(PROJECT, "devices", "yinxun2", "capture")
CAL = json.load(open(os.path.join(PROJECT, "products", "detection", "config",
                                  "yinxun2_reference_calibration.json"), encoding="utf-8"))
A, B, PITCH = CAL["axis"]["a"], CAL["axis"]["b_m"], CAL["yin_pitch_m"]
W, GUARD = 2048, 0.005
ANCHOR = {"P3": (3.3, 3.6), "P4": (5.4, 5.68), "P7": (9.75, 10.55), "P8": (10.8, 12.75)}
SPAN = {"S2": (1.9, 2.3), "OUT": (0.9, 2.3)}
K, PL = 8, 256
OVERLAPS = {"0": 4, "25": 3, "50": 2, "75": 1}  # 步长 = m*512 点
IDS = np.arange(1, 9)
SESS = {
    "11-18": ("jumpers_C01U_C08U_4r_20261118_141110", ["round_0001", "round_0002", "round_0003", "round_0004"]),
    "11-19": ("jumpers_C01U_C08U_rep_4r_20261119_091246", ["round_0001", "round_0002", "round_0003", "round_0004"]),
    "12-01": ("jumpers_C01_08_L01_08_4r_20261201_140238", ["r1", "r2", "r3", "r4"]),
    "12-04": ("jumpers_C01_08_L01_08_1r_20261204_141339", [""]),
}


def native(ref):
    return A * ref + B


def maxw(v, lo, hi):
    i0, i1 = max(0, int(lo / PITCH)), min(len(v) - 1, int(hi / PITCH))
    k = i0 + int(np.argmax(v[i0:i1 + 1]))
    return k * PITCH


def prep(x):
    w = 4
    pad = np.pad(x, (w // 2, w // 2), mode="edge")
    sm = np.convolve(pad, np.ones(w) / w, mode="valid")[:len(x)]
    r = x - sm
    return (r - r.mean()) / (r.std() + 1e-12)


def window_feats(levels, anchor, near):
    ap = maxw(levels, native(ANCHOR[anchor][0]), native(ANCHOR[anchor][1]))
    np_ = maxw(levels, native(ANCHOR[near][0]), native(ANCHOR[near][1]))
    if not (SPAN["S2" if anchor == "P4" else "OUT"][0] <= (ap - np_) / A
            <= SPAN["S2" if anchor == "P4" else "OUT"][1]):
        return None
    end_idx = int(np.floor((ap - GUARD) / PITCH))
    near_idx = int(np.ceil((np_ + GUARD) / PITCH))
    idx = end_idx - W
    wins = []
    while idx >= near_idx:
        w = levels[idx:idx + W]
        full = prep(w)
        p = w.reshape(K, PL)
        p = p - p.mean(1, keepdims=True)
        p = p / (p.std(1, keepdims=True) + 1e-12)
        wins.append((full, p))
        idx -= 512
    return wins


def aggregate(wins, m):
    sel = wins[::m]
    full = np.mean([w[0] for w in sel], axis=0)
    full = full / (np.linalg.norm(full) + 1e-12)
    patch = np.mean([w[1] for w in sel], axis=0)
    patch = patch / (np.linalg.norm(patch, axis=1, keepdims=True) + 1e-12)
    return full.astype(np.float32), patch.astype(np.float32)


def load_session(name):
    d, rounds = SESS[name]
    root = os.path.join(CAP, d)
    out = {o: {"S2": {"full": [], "patch": [], "round": [], "in": [], "out": [], "frame": []},
               "OUT": {"full": [], "patch": [], "round": [], "in": [], "out": [], "frame": []}}
           for o in OVERLAPS}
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
                    wins = window_feats(v, an, nr)
                    if not wins:
                        continue
                    for o, m in OVERLAPS.items():
                        full, patch = aggregate(wins, m)
                        out[o][seg]["full"].append(full)
                        out[o][seg]["patch"].append(patch)
                        out[o][seg]["round"].append(ri)
                        out[o][seg]["in"].append(ic)
                        out[o][seg]["out"].append(oc)
                        out[o][seg]["frame"].append(fr)
    for o in OVERLAPS:
        for seg in ("S2", "OUT"):
            for k in ("full", "patch", "round", "in", "out", "frame"):
                out[o][seg][k] = np.array(out[o][seg][k])
    return out


def eval_pair(reg, qry, o, seg, n, g):
    idkey = "in" if seg == "S2" else "out"
    Rf, Rp = reg[o][seg]["full"], reg[o][seg]["patch"]
    yreg = reg[o][seg][idkey]
    Pf = np.stack([T.unit(Rf[yreg == i].mean(0)) for i in IDS])
    Pp = np.stack([np.stack([T.unit(Rp[yreg == i, k].mean(0)) for k in range(K)]) for i in IDS])
    Q = qry[o][seg]
    route_keys = np.stack([Q["round"], Q["in"], Q["out"]], axis=1)
    _, inv = np.unique(route_keys, axis=0, return_inverse=True)
    groups = {}
    for row, gidx in enumerate(inv):
        groups.setdefault(int(gidx), []).append(row)
    sf, sp, ys = [], [], []
    for gidx, rows in groups.items():
        rows.sort(key=lambda r: Q["frame"][r])
        for s in range(0, len(rows) - n + 1, n):
            rr = rows[s:s + n]
            f = Q["full"][rr].mean(0)
            f = f / (np.linalg.norm(f) + 1e-12)
            sf.append(f @ Pf.T)
            p = Q["patch"][rr].mean(0)
            p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
            sp.append(np.stack([np.median([p[k] @ Pp[i][k] for k in range(K)]) for i in range(8)]))
            ys.append(int(np.bincount(Q[idkey][rr]).argmax()))
    y = np.array(ys)
    pos = y - 1

    def met(S):
        corr = IDS[S.argmax(1)] == y
        gen = S[np.arange(len(y)), pos]
        imp = S.copy(); imp[np.arange(len(y)), pos] = -2
        auc, eer = T.cn.auc_eer(gen, imp.max(1))
        return {"rank1": float(corr.mean()), "auc": float(auc), "eer": float(eer), "blocks": int(len(y))}

    return {"full": met(np.stack(sf)), "patch": met(np.stack(sp))}


def main():
    torch = __import__("torch")
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    t0 = time.time()
    data = {}
    for s in SESS:
        print("load", s)
        data[s] = load_session(s)
    print("loaded %.1f s" % (time.time() - t0))
    pairs = [("12-01", "12-04"), ("11-18", "11-19"), ("12-01", "11-18")]
    out = {}
    for a, b in pairs:
        for o in OVERLAPS:
            for seg, g in (("S2", 0), ("OUT", 1)):
                for n in (1, 4, 8):
                    r = eval_pair(data[a], data[b], o, seg, n, g)
                    out["%s→%s_O%s_%s_N%d" % (a, b, o, seg, n)] = r
                    print("%s→%s O%s %s N%d full %.3f patch %.3f"
                          % (a, b, o, seg, n, r["full"]["rank1"], r["patch"]["rank1"]))
    with open(os.path.join(PROJECT, "CNN", "runs", "jumper_puf", "window_overlap_20261206.json"),
              "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)
    print("done %.1f s" % (time.time() - t0))


if __name__ == "__main__":
    # T.unit / T.cn 复用
    import sys
    sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
    import train16_joint as T
    main()
