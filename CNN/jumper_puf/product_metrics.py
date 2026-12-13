# -*- coding: utf-8 -*-
"""按现有 0% 重叠数据推算产品侧指标（raw full / raw patch）。

协议：
  注册 12-01（全部轮）→ 查询 11-19（重插/跨天）、12-04（同域）、11-18（跨域）
  阈值 θ = 11-19 真实类分数 p5（FNIR=5%）
  判定：取最高分 ID；max<θ 为拒识；max≥θ 且 ID 错为误识。
  LOCO 未知：查询真实身份 h 时，未知分数 = 其余 7 类最高分（等价留一类注册）。
输出：CNN/runs/jumper_puf/product_metrics_20261206.json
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


def blocks(d, seg, n):
    idkey = "in" if seg == "S2" else "out"
    Q = d["0"][seg]  # 0% 重叠
    rk = np.stack([Q["round"], Q["in"], Q["out"]], axis=1)
    _, inv = np.unique(rk, axis=0, return_inverse=True)
    groups = {}
    for row, g in enumerate(inv):
        groups.setdefault(int(g), []).append(row)
    F, P, Y = [], [], []
    for g, rows in groups.items():
        rows.sort(key=lambda r: Q["frame"][r])
        for s in range(0, len(rows) - n + 1, n):
            rr = rows[s:s + n]
            f = Q["full"][rr].mean(0)
            F.append(f / (np.linalg.norm(f) + 1e-12))
            p = Q["patch"][rr].mean(0)
            P.append(p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12))
            Y.append(int(np.bincount(Q[idkey][rr]).argmax()))
    return np.stack(F), np.stack(P), np.array(Y)


def protos(d, seg):
    Q = d["0"][seg]
    idkey = "in" if seg == "S2" else "out"
    y = Q[idkey]
    Pf = np.stack([T.unit(Q["full"][y == i].mean(0)) for i in IDS])
    Pp = np.stack([np.stack([T.unit(Q["patch"][y == i, k].mean(0)) for k in range(K)]) for i in IDS])
    return Pf, Pp


def scores(F, P, Pf, Pp):
    Sf = F @ Pf.T
    Sp = np.stack([np.stack([np.median([P[b, k] @ Pp[i][k] for k in range(K)])
                             for i in range(8)]) for b in range(len(P))])
    return Sf, Sp


def metrics(S, y, theta):
    top = IDS[S.argmax(1)]
    mx = S.max(1)
    accept = mx >= theta
    correct = top == y
    rec = float(np.mean(accept & correct))
    wrong = float(np.mean(accept & ~correct))
    rej = float(np.mean(~accept))
    gen = S[np.arange(len(y)), y - 1]
    imp = S.copy(); imp[np.arange(len(y)), y - 1] = -2
    # LOCO 未知分数 = 其余 7 类最高分
    unk = imp.max(1)
    far = float(np.mean(unk >= theta))
    return {"n": int(len(y)), "theta": float(theta),
            "recognition_rate": rec, "false_reject_rate": rej,
            "misidentification_rate": wrong, "reject_rate": rej,
            "genuine_med": float(np.median(gen)),
            "far_unknown": far, "open_set_rejection": 1.0 - far,
            "unknown_n": int(len(y))}


def main():
    data = {s: W.load_session(s) for s in ("12-01", "11-19", "12-04", "11-18")}
    out = {}
    for seg, gname in (("OUT", "load"), ("S2", "conn")):
        Pf, Pp = protos(data["12-01"], seg)
        for method in ("full", "patch"):
            for n in (1, 4, 8):
                F19, P19, y19 = blocks(data["11-19"], seg, n)
                Sf19, Sp19 = scores(F19, P19, Pf, Pp)
                S19 = Sf19 if method == "full" else Sp19
                theta = float(np.percentile(S19[np.arange(len(y19)), y19 - 1], 5))
                vals = {}
                for s in ("11-19", "12-04", "11-18"):
                    F, P, y = blocks(data[s], seg, n)
                    Sf, Sp = scores(F, P, Pf, Pp)
                    S = Sf if method == "full" else Sp
                    vals[s] = metrics(S, y, theta)
                key = "%s_%s_N%d" % (gname, method, n)
                out[key] = vals
                print("\n%s  theta=%.4f" % (key, theta))
                for s, m in vals.items():
                    print("  %-6s n=%4d 识别 %.3f 误拒 %.3f 误识 %.3f 开集拒识 %.3f"
                          % (s, m["n"], m["recognition_rate"], m["false_reject_rate"],
                             m["misidentification_rate"], m["open_set_rejection"]))
    with open(os.path.join(OUT, "product_metrics_20261206.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
