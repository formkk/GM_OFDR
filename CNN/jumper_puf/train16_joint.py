# -*- coding: utf-8 -*-
"""16 身份联合训练（S2 8 + OUT 8，分组原型；跨会话正对 + 多帧块）。

数据：
  训练：12-01(S2/OUT) + 11-18(S2/OUT) + 11-16(S2 辅助，伪标签 C-01~C-08)
  验证：11-19（OUT 重插；S2 跨天）
  测试：12-04（S2/OUT）
输入：同一路由连续 4 帧的全部窗口求均值（再零均值/单位方差）。
输出：CNN/runs/jumper_puf/puf16_joint_20261206.json
"""

from __future__ import annotations

import argparse
import json
import os
import time

import numpy as np
import torch
import torch.nn.functional as F

import cnn_denoise as cn

PROJECT = r"C:\Mycode\GM-OFDR"
CAP = os.path.join(PROJECT, "devices", "yinxun2", "capture")
OUT = os.path.join(PROJECT, "CNN", "runs", "jumper_puf")
S116 = os.path.join(CAP, "full64_4f_20261116_174053")
CAL = json.load(open(os.path.join(PROJECT, "products", "detection", "config",
                                  "yinxun2_reference_calibration.json"), encoding="utf-8"))
A, B, PITCH = CAL["axis"]["a"], CAL["axis"]["b_m"], CAL["yin_pitch_m"]
PTS, GUARD = 2048, 0.005
IDS = np.arange(1, 9)
PATHS = {
    "12-01": "jumper_windows_C01_08_L01_08_roll4_20261201",
    "11-18": "jumper_windows_C01U_C08U_20261118",
    "11-19": "jumper_windows_C01U_C08U_rep_20261119",
    "12-04": "jumper_windows_C01_08_L01_08_1r_20261204",
}


def unit(v):
    return v / (np.linalg.norm(v) + 1e-12)


# ---------- 11-16 S2 现场抽窗 ----------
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


def load_1116_s2():
    rows = []
    for route in sorted(os.listdir(S116)):
        rd = os.path.join(S116, route)
        if not os.path.isdir(rd):
            continue
        ic, oc = int(route[2:4]), int(route[8:10])
        for f, fn in enumerate(sorted(os.listdir(rd))):
            if not fn.startswith("frame_"):
                continue
            v = np.fromfile(os.path.join(rd, fn), dtype="<f8")
            ap = maxw(v, native(5.4), native(5.68))
            np_ = maxw(v, native(3.3), native(3.6))
            if not (1.9 <= (ap - np_) / A <= 2.3):
                continue
            st = int(round((ap - GUARD - PTS * PITCH) / PITCH))
            rows.append((1, ic, oc, f, 0, prep(v[st:st + PTS]).astype(np.float32)))
    rows.sort(key=lambda t: (t[0], t[1], t[2], t[3], t[4]))
    return {
        "X": np.stack([r[5] for r in rows]),
        "round": np.array([r[0] for r in rows]),
        "in_ch": np.array([r[1] for r in rows]),
        "out_ch": np.array([r[2] for r in rows]),
        "frame": np.array([r[3] for r in rows]),
        "window": np.array([r[4] for r in rows]),
    }


def load_session(name):
    if name == "11-16":
        return {"S2": load_1116_s2()}
    d = cn.load(os.path.join(CAP, PATHS[name]), PTS)
    out = {}
    for seg in ("S2", "OUT"):
        m = d["seg"] == seg
        out[seg] = {k: d[k][m] for k in ("X", "round", "in_ch", "out_ch", "frame", "window")}
    return out


def blocks(d, seg, n, session_name):
    """同一路由连续 n 帧的所有窗口求均值；返回块与标签。"""
    keys = np.stack([d["round"], d["in_ch"], d["out_ch"], d["frame"]], axis=1)
    groups = {}
    for row, key in enumerate(keys):
        groups.setdefault(tuple(int(x) for x in key), []).append(row)
    by_route = {}
    for (rnd, ic, oc, fr), rows in groups.items():
        by_route.setdefault((rnd, ic, oc), []).append((fr, rows))
    X, y, g, sess, rnds, starts = [], [], [], [], [], []
    for (rnd, ic, oc), items in sorted(by_route.items()):
        items.sort()
        frames = [f for f, _ in items]
        for s in range(0, len(frames) - n + 1, n):
            rows = [row for _, rr in items[s:s + n] for row in rr]
            v = d["X"][rows].mean(0)
            v = (v - v.mean()) / (v.std() + 1e-12)
            X.append(unit(v))
            y.append(ic if seg == "S2" else oc)
            g.append(0 if seg == "S2" else 1)
            sess.append(session_name)
            rnds.append(rnd)
            starts.append(frames[s])
    return (np.stack(X).astype(np.float32), np.array(y, np.int64),
            np.array(g, np.int64), np.array(sess), np.array(rnds), np.array(starts))


def build_train():
    parts = []
    for name in ("12-01", "11-18"):
        ds = load_session(name)
        for seg in ("S2", "OUT"):
            parts.append(blocks(ds[seg], seg, 4, name))
    parts.append(blocks(load_session("11-16")["S2"], "S2", 4, "11-16"))
    return tuple(np.concatenate([p[i] for p in parts]) for i in range(6))


def build_train_windows():
    """单窗训练集：12-01/11-18 两组 + 11-16 S2 辅助。"""
    parts = []
    for name in ("12-01", "11-18"):
        ds = load_session(name)
        for seg in ("S2", "OUT"):
            d = ds[seg]
            parts.append((d["X"],
                          d["in_ch"] if seg == "S2" else d["out_ch"],
                          np.full(len(d["X"]), 0 if seg == "S2" else 1, np.int64),
                          np.array([name] * len(d["X"]))))
    d = load_session("11-16")["S2"]
    parts.append((d["X"], d["in_ch"], np.zeros(len(d["X"]), np.int64),
                  np.array(["11-16"] * len(d["X"]))))
    return tuple(np.concatenate([p[i] for p in parts]) for i in range(4))


def block_groups(d, seg, n):
    """返回连续 n 帧的窗口行索引与标签（用于“逐窗嵌入后平均”评估）。"""
    keys = np.stack([d["round"], d["in_ch"], d["out_ch"], d["frame"]], axis=1)
    groups = {}
    for row, key in enumerate(keys):
        groups.setdefault(tuple(int(x) for x in key), []).append(row)
    by_route = {}
    for (rnd, ic, oc, fr), rows in groups.items():
        by_route.setdefault((rnd, ic, oc), []).append((fr, rows))
    out = []
    for (rnd, ic, oc), items in sorted(by_route.items()):
        items.sort()
        frames = [f for f, _ in items]
        for s in range(0, len(frames) - n + 1, n):
            rows = [row for _, rr in items[s:s + n] for row in rr]
            out.append((np.array(rows), ic if seg == "S2" else oc))
    return out


def build_eval(name, n):
    ds = load_session(name)
    return {seg: blocks(ds[seg], seg, n, name) for seg in ("S2", "OUT")}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--epochs", type=int, default=60)
    ap.add_argument("--batches", type=int, default=16)
    ap.add_argument("--k", type=int, default=16)
    ap.add_argument("--support", type=int, default=64)
    ap.add_argument("--out", default=os.path.join(OUT, "puf16_joint_20261206.json"))
    args = ap.parse_args()
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    device = torch.device("cpu")
    torch.manual_seed(0)
    np.random.seed(0)

    Xtr, ytr, gtr, str_ = build_train_windows()
    print("训练窗 %d：S2 %d / OUT %d" % (len(Xtr), int((gtr == 0).sum()), int((gtr == 1).sum())))

    sup_idx, qry_idx = [], []
    for g in (0, 1):
        for i in IDS:
            idx = np.flatnonzero((gtr == g) & (ytr == i))
            rng = np.random.default_rng(100 * g + i)
            rng.shuffle(idx)
            sup_idx.extend(idx[:args.support].tolist())
            qry_idx.extend(idx[args.support:].tolist())
    sup_idx = np.array(sup_idx)
    qry_idx = np.array(qry_idx)

    model = cn.Encoder(64).to(device)
    opt = torch.optim.Adam(model.parameters(), lr=1e-3)
    Xs = torch.from_numpy(Xtr[sup_idx]).to(device)
    ys = torch.from_numpy(ytr[sup_idx] - 1).to(device)
    gs = torch.from_numpy(gtr[sup_idx]).to(device)
    qX = Xtr[qry_idx]
    qy = ytr[qry_idx] - 1
    qg = gtr[qry_idx]
    qs = np.array([str_[i] for i in qry_idx])
    rng = np.random.default_rng(0)

    def session_pick(g, i):
        pool = np.flatnonzero((qg == g) & (qy == i))
        sessions = np.unique(qs[pool])
        s = sessions[rng.integers(len(sessions))]
        cand = pool[qs[pool] == s]
        return int(cand[rng.integers(len(cand))])

    hist = []
    t0 = time.time()
    for ep in range(args.epochs):
        model.eval()
        with torch.no_grad():
            es = model(Xs)
            P = []
            for g in (0, 1):
                P.append(np.stack([unit(es[(gs == g) & (ys == i)].mean(0).cpu().numpy())
                                   for i in range(8)]))
            P = [torch.from_numpy(p.astype(np.float32)).to(device) for p in P]
        model.train()
        tot, ce_sum, cons_sum = 0.0, 0.0, 0.0
        for _ in range(args.batches):
            idx = []
            for g in (0, 1):
                for i in range(8):
                    for _ in range(args.k):
                        idx.append(session_pick(g, i))
            idx = np.array(idx)
            xb = cn.augment(torch.from_numpy(qX[idx]).to(device), rng)
            yb = torch.from_numpy(qy[idx]).to(device)
            gb = torch.from_numpy(qg[idx]).to(device)
            e = model(xb)
            ce = 0.0
            for g in (0, 1):
                m = gb == g
                if m.any():
                    ce = ce + F.cross_entropy(16.0 * (e[m] @ P[g].T), yb[m])
            # 跨会话一致性：同身份不同会话的嵌入均值互相接近
            cons, cnt = 0.0, 0
            sb = qs[idx]
            for g in (0, 1):
                for i in range(8):
                    m = (gb == g) & (yb == i)
                    if not m.any():
                        continue
                    ss = sb[m.cpu().numpy()]
                    uniq = np.unique(ss)
                    if len(uniq) < 2:
                        continue
                    means = torch.stack([e[m][torch.from_numpy(ss == s).to(device)].mean(0)
                                         for s in uniq])
                    means = F.normalize(means, dim=1)
                    cos = means @ means.T
                    cons = cons + (1.0 - cos[torch.triu(torch.ones_like(cos), 1).bool()].mean())
                    cnt += 1
            loss = ce + (0.5 * cons / max(1, cnt))
            opt.zero_grad()
            loss.backward()
            opt.step()
            tot += float(loss)
            ce_sum += float(ce)
            cons_sum += float(cons / max(1, cnt))
        hist.append({"epoch": ep + 1, "loss": tot / args.batches,
                     "ce": ce_sum / args.batches, "cons": cons_sum / args.batches})
        if (ep + 1) % 5 == 0:
            print("epoch %d  loss %.3f  ce %.3f  cons %.3f" % (ep + 1, hist[-1]["loss"],
                                                               hist[-1]["ce"], hist[-1]["cons"]))

    # 评估原型：训练窗全量
    run_dir = os.path.join(OUT, "weights", "puf16_joint_20261206")
    os.makedirs(run_dir, exist_ok=True)
    torch.save(model.state_dict(), os.path.join(run_dir, "model.pt"))
    model.eval()
    with torch.no_grad():
        eall = cn.embedding(model, Xtr, device)
    proto = {g: np.stack([unit(eall[(gtr == g) & (ytr == i)].mean(0)) for i in IDS])
             for g in (0, 1)}
    raw_proto = {g: np.stack([unit(Xtr[(gtr == g) & (ytr == i)].mean(0)) for i in IDS])
                 for g in (0, 1)}

    def eval_split(name, n):
        res = {}
        ds = load_session(name)
        for seg, g in (("S2", 0), ("OUT", 1)):
            d = ds[seg]
            Zall = cn.embedding(model, d["X"], device)
            blks = block_groups(d, seg, n)
            Zb = np.stack([unit(Zall[rows].mean(0)) for rows, _ in blks])
            Rb = np.stack([unit(d["X"][rows].mean(0)) for rows, _ in blks])
            y = np.array([lab for _, lab in blks])
            S = Zb @ proto[g].T
            pos = y - 1
            corr = IDS[S.argmax(1)] == y
            gen = S[np.arange(len(y)), pos]
            imp = S.copy()
            imp[np.arange(len(y)), pos] = -2
            imp = imp.max(1)
            auc, eer = cn.auc_eer(gen, imp)
            R = Rb @ raw_proto[g].T
            rcorr = IDS[R.argmax(1)] == y
            rgen = R[np.arange(len(y)), pos]
            rimp = R.copy()
            rimp[np.arange(len(y)), pos] = -2
            rauc, reer = cn.auc_eer(rgen, rimp.max(1))
            res[seg] = {"n": n, "blocks": int(len(y)),
                        "cnn": {"rank1": float(corr.mean()), "auc": float(auc), "eer": float(eer),
                                "gen": gen, "max": S.max(1), "corr": corr},
                        "raw": {"rank1": float(rcorr.mean()), "auc": float(rauc), "eer": float(reer)}}
        return res

    results = {}
    thetas = {}
    for n in (1, 4, 8):
        val = eval_split("11-19", n)
        for seg in ("S2", "OUT"):
            thetas[(seg, n)] = float(np.percentile(val[seg]["cnn"]["gen"], 5))
        results["11-19_N%d" % n] = val
        results["12-04_N%d" % n] = eval_split("12-04", n)

    out = {"config": vars(args), "train_blocks": int(len(Xtr)),
           "train_split": "12-01 + 11-18 + 11-16 S2", "val": "11-19", "test": "12-04",
           "history": hist, "theta": {"%s_N%d" % k: v for k, v in thetas.items()},
           "results": {}}
    for split, val in results.items():
        out["results"][split] = {}
        for seg in ("S2", "OUT"):
            r = val[seg]
            th = thetas[(seg, int(split.split("_N")[1]))]
            acc = r["cnn"]["max"] >= th
            out["results"][split][seg] = {
                "blocks": r["blocks"],
                "cnn": {"rank1": r["cnn"]["rank1"], "auc": r["cnn"]["auc"], "eer": r["cnn"]["eer"],
                        "accept_rate": float(acc.mean()),
                        "id_acc_accepted": float(r["cnn"]["corr"][acc].mean()) if acc.any() else None},
                "raw": r["raw"],
            }
            print("%s %s N=%d  CNN rank1 %.3f AUC %.3f | 原始 rank1 %.3f AUC %.3f | 接受 %.3f"
                  % (split, seg, r["n"], r["cnn"]["rank1"], r["cnn"]["auc"],
                     r["raw"]["rank1"], r["raw"]["auc"], float(acc.mean())))

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)
    print("训练 %.1f s，写出 %s" % (time.time() - t0, args.out))


if __name__ == "__main__":
    main()
