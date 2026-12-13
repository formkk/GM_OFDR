# -*- coding: utf-8 -*-
"""L1/L2 局部描述子消融：8×256 patch、patch 内 GAP、位置感知原型。

L1：patch 级原型 CE。
L2：L1 + 跨会话同身份/同 patch 一致性。
数据与划分同 train16_joint：训练 12-01+11-18+11-16 S2，验证 11-19，测试 12-04。
输出：CNN/runs/jumper_puf/patch_ld_<variant>_20261206.json
"""

from __future__ import annotations

import argparse
import json
import os
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

import cnn_denoise as cn
import train16_joint as T

OUT = os.path.join(T.PROJECT, "CNN", "runs", "jumper_puf")
DEV = torch.device("cpu")
IDS = T.IDS
K, L = 8, 256


class PatchEncoder(nn.Module):
    def __init__(self, dim=64):
        super().__init__()
        self.net = nn.Sequential(
            nn.Conv1d(1, 32, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(32, 64, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(64, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(128, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.AdaptiveAvgPool1d(1))
        self.fc = nn.Linear(128, dim)

    def forward(self, x):
        h = self.net(x.unsqueeze(1)).squeeze(-1)
        return F.normalize(self.fc(h), dim=1)


def patches(x):
    p = x.reshape(len(x), K, L).astype(np.float32)
    p = p - p.mean(2, keepdims=True)
    p = p / (p.std(2, keepdims=True) + 1e-12)
    return p.reshape(len(x) * K, L)


def wdesc_np(e):
    z = e.mean(1)
    return z / (np.linalg.norm(z, axis=1, keepdims=True) + 1e-12)


def wdesc_t(e):
    return F.normalize(e.mean(1), dim=1)


def embed_patches(model, X):
    P = patches(X)
    outs = []
    with torch.no_grad():
        for s in range(0, len(P), 2048):
            outs.append(model(torch.from_numpy(P[s:s + 2048]).to(DEV)).cpu().numpy())
    return np.concatenate(outs).reshape(len(X), K, -1)


def train(model, Xtr, ytr, gtr, str_, args, variant):
    torch.manual_seed(0)
    rng = np.random.default_rng(0)
    sup, qry = [], []
    for g in (0, 1):
        for i in IDS:
            idx = np.flatnonzero((gtr == g) & (ytr == i))
            rng.shuffle(idx)
            sup.extend(idx[:args.support].tolist())
            qry.extend(idx[args.support:].tolist())
    sup, qry = np.array(sup), np.array(qry)
    Xs = Xtr[sup]
    ys = ytr[sup] - 1
    gs = gtr[sup]
    qX, qy, qg = Xtr[qry], ytr[qry] - 1, gtr[qry]
    qs = np.array([str_[i] for i in qry])
    by_sess = {}
    for g in (0, 1):
        for i in range(8):
            pool = np.flatnonzero((qg == g) & (qy == i))
            for s in np.unique(qs[pool]):
                by_sess[(g, i, s)] = pool[qs[pool] == s]
    sessions = {g: sorted({k[2] for k in by_sess if k[0] == g}) for g in (0, 1)}
    opt = torch.optim.Adam(model.parameters(), lr=args.lr)
    hist = []
    t0 = time.time()
    for ep in range(args.epochs):
        model.eval()
        with torch.no_grad():
            # support 窗口级原型：局部描述子均值
            es = wdesc_np(embed_patches(model, Xs))
            proto = {g: np.stack([T.unit(es[(gs == g) & (ys == i)].mean(0)) for i in range(8)])
                     for g in (0, 1)}
        proto = {g: torch.from_numpy(proto[g].astype(np.float32)).to(DEV) for g in (0, 1)}
        model.train()
        tot, ce_sum, cons_sum = 0.0, 0.0, 0.0
        for _ in range(args.batches):
            idx, ssel = [], []
            for g in (0, 1):
                for i in range(8):
                    ss = sessions[g]
                    for j in range(8):
                        s = ss[j % len(ss)]
                        pool = by_sess.get((g, i, s))
                        if pool is None or len(pool) == 0:
                            pool = by_sess[(g, i, ss[0])]
                        idx.append(int(pool[rng.integers(len(pool))]))
                        ssel.append(s)
            idx = np.array(idx)
            ssel = np.array(ssel)
            xb = cn.augment(torch.from_numpy(qX[idx]).to(DEV), rng)
            yb = torch.from_numpy(qy[idx]).to(DEV)
            gb = torch.from_numpy(qg[idx]).to(DEV)
            e = embed_patches_tensor(model, xb)  # B,K,64
            z = wdesc_t(e)
            ce = 0.0
            for g in (0, 1):
                m = gb == g
                if m.any():
                    ce = ce + F.cross_entropy(16.0 * (z[m] @ proto[g].T), yb[m])
            cons, cnt = 0.0, 0
            if variant == "l2":
                for g in (0, 1):
                    for i in range(8):
                        m = (gb == g) & (yb == i)
                        if not m.any():
                            continue
                        ss = ssel[m.cpu().numpy()]
                        uniq = np.unique(ss)
                        if len(uniq) < 2:
                            continue
                        means = torch.stack([z[m][torch.from_numpy(ss == s).to(DEV)].mean(0)
                                             for s in uniq])
                        means = F.normalize(means, dim=1)
                        cos = means @ means.T
                        cons = cons + (1.0 - cos[torch.triu(torch.ones_like(cos), 1).bool()].mean())
                        cnt += 1
            loss = ce + (0.5 * cons / max(1, cnt) if variant == "l2" else 0.0)
            opt.zero_grad(); loss.backward(); opt.step()
            tot += float(loss)
            ce_sum += float(ce)
            if variant == "l2":
                cons_sum += float(cons / max(1, cnt))
        hist.append({"epoch": ep + 1, "loss": tot / args.batches,
                     "ce": ce_sum / args.batches, "cons": cons_sum / args.batches})
        if (ep + 1) % 5 == 0:
            print("epoch %d loss %.3f ce %.3f cons %.3f" % (ep + 1, hist[-1]["loss"],
                                                            hist[-1]["ce"], hist[-1]["cons"]))
    return hist, round(time.time() - t0, 1)


def embed_patches_tensor(model, xb):
    B = len(xb)
    p = xb.reshape(B * K, L, 1).squeeze(-1)
    p = p - p.mean(1, keepdim=True)
    p = p / (p.std(1, keepdim=True) + 1e-12)
    return model(p).reshape(B, K, -1)


def evaluate(model, Xtr, ytr, gtr, splits=("11-19", "12-04")):
    model.eval()
    etr = embed_patches(model, Xtr)  # N,K,64
    ztr = wdesc_np(etr)
    proto_patch, proto_win = {}, {}
    for g in (0, 1):
        m = gtr == g
        proto_patch[g] = np.stack([np.stack([T.unit(etr[m][ytr[m] == i, k].mean(0)) for i in IDS])
                                   for k in range(K)])
        proto_win[g] = np.stack([T.unit(ztr[m][ytr[m] == i].mean(0)) for i in IDS])

    def metrics(S, y):
        pos = y - 1
        corr = IDS[S.argmax(1)] == y
        gen = S[np.arange(len(y)), pos]
        imp = S.copy(); imp[np.arange(len(y)), pos] = -2
        auc, eer = cn.auc_eer(gen, imp.max(1))
        return {"rank1": float(corr.mean()), "auc": float(auc), "eer": float(eer),
                "blocks": int(len(y))}

    out = {}
    for name in splits:
        ds = T.load_session(name)
        for n in (1, 4, 8):
            for seg, g in (("S2", 0), ("OUT", 1)):
                d = ds[seg]
                Z = embed_patches(model, d["X"])  # Nwin,K,64
                blks = T.block_groups(d, seg, n)
                sw, sp, ys = [], [], []
                for rows, lab in blks:
                    zavg = Z[rows].mean(0)  # K,64
                    sw.append(wdesc_np(zavg[None])[0] @ proto_win[g].T)
                    z = zavg / (np.linalg.norm(zavg, axis=1, keepdims=True) + 1e-12)
                    sp.append(np.stack([np.median([z[k] @ proto_patch[g][k][i] for k in range(K)])
                                        for i in range(8)]))
                    ys.append(lab)
                y = np.array(ys)
                out["%s_%s_N%d" % (name, seg, n)] = {
                    "win": metrics(np.stack(sw), y),
                    "patch_median": metrics(np.stack(sp), y)}
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--variant", required=True, choices=["l1", "l2"])
    ap.add_argument("--epochs", type=int, default=60)
    ap.add_argument("--batches", type=int, default=16)
    ap.add_argument("--support", type=int, default=64)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--out", default="")
    args = ap.parse_args()
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    Xtr, ytr, gtr, str_ = T.build_train_windows()
    model = PatchEncoder(64)
    hist, secs = train(model, Xtr, ytr, gtr, str_, args, args.variant)
    wdir = os.path.join(OUT, "weights", "patch_ld_%s_20261206" % args.variant)
    os.makedirs(wdir, exist_ok=True)
    torch.save(model.state_dict(), os.path.join(wdir, "model.pt"))
    res = {"variant": args.variant, "config": vars(args), "history": hist,
           "train_seconds": secs, "eval": evaluate(model, Xtr, ytr, gtr)}
    out = args.out or os.path.join(OUT, "patch_ld_%s_20261206.json" % args.variant)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(res, f, ensure_ascii=False, indent=2)
    print("写出", out)


if __name__ == "__main__":
    main()
