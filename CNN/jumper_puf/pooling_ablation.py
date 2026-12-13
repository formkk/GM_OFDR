# -*- coding: utf-8 -*-
"""GAP 责任消融：attention pooling / mean+std+max / patch 局部匹配。

协议与 train16_joint 一致：16 身份，训练 12-01+11-18+11-16 S2，验证 11-19，测试 12-04；
单窗训练，N=1/4/8 逐窗嵌入平均。输出 CNN/runs/jumper_puf/pooling_ablation_20261206.json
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


class EncAttn(nn.Module):
    def __init__(self, dim=64):
        super().__init__()
        self.trunk = nn.Sequential(
            nn.Conv1d(1, 32, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(32, 64, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(64, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(128, 128, 9, stride=2, padding=4), nn.GELU())
        self.att = nn.Conv1d(128, 1, 1)
        self.fc = nn.Linear(128, dim)

    def forward(self, x):
        h = self.trunk(x.unsqueeze(1))
        a = torch.softmax(self.att(h).squeeze(1), dim=1)
        z = (h * a.unsqueeze(1)).sum(-1)
        return F.normalize(self.fc(z), dim=1)


class EncStats(nn.Module):
    def __init__(self, dim=64):
        super().__init__()
        self.trunk = nn.Sequential(
            nn.Conv1d(1, 32, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(32, 64, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(64, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(128, 128, 9, stride=2, padding=4), nn.GELU())
        self.fc = nn.Linear(384, dim)

    def forward(self, x):
        h = self.trunk(x.unsqueeze(1))
        z = torch.cat([h.mean(-1), h.std(-1, unbiased=False), h.max(-1).values], dim=1)
        return F.normalize(self.fc(z), dim=1)


def train_encoder(model, Xtr, ytr, gtr, str_, epochs=60, batches=16, k=16, support=64):
    torch.manual_seed(0)
    rng = np.random.default_rng(0)
    sup, qry = [], []
    for g in (0, 1):
        for i in IDS:
            idx = np.flatnonzero((gtr == g) & (ytr == i))
            rng.shuffle(idx)
            sup.extend(idx[:support].tolist())
            qry.extend(idx[support:].tolist())
    sup, qry = np.array(sup), np.array(qry)
    Xs = torch.from_numpy(Xtr[sup]).to(DEV)
    ys = torch.from_numpy(ytr[sup] - 1).to(DEV)
    gs = torch.from_numpy(gtr[sup]).to(DEV)
    qX, qy, qg = Xtr[qry], ytr[qry] - 1, gtr[qry]
    qs = np.array([str_[i] for i in qry])
    opt = torch.optim.Adam(model.parameters(), lr=1e-3)
    hist = []

    def pick(g, i):
        pool = np.flatnonzero((qg == g) & (qy == i))
        sess = np.unique(qs[pool])
        s = sess[rng.integers(len(sess))]
        cand = pool[qs[pool] == s]
        return int(cand[rng.integers(len(cand))])

    tie = time.time()
    for ep in range(epochs):
        model.eval()
        with torch.no_grad():
            es = model(Xs)
            P = []
            for g in (0, 1):
                P.append(torch.from_numpy(np.stack([
                    T.unit(es[(gs == g) & (ys == i)].mean(0).cpu().numpy()) for i in range(8)
                ]).astype(np.float32)).to(DEV))
        model.train()
        tot, cons_sum = 0.0, 0.0
        for _ in range(batches):
            idx = []
            for g in (0, 1):
                for i in range(8):
                    for _ in range(k):
                        idx.append(pick(g, i))
            idx = np.array(idx)
            xb = cn.augment(torch.from_numpy(qX[idx]).to(DEV), rng)
            yb = torch.from_numpy(qy[idx]).to(DEV)
            gb = torch.from_numpy(qg[idx]).to(DEV)
            e = model(xb)
            ce = 0.0
            for g in (0, 1):
                m = gb == g
                if m.any():
                    ce = ce + F.cross_entropy(16.0 * (e[m] @ P[g].T), yb[m])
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
                    means = torch.stack([e[m][torch.from_numpy(ss == s).to(DEV)].mean(0) for s in uniq])
                    means = F.normalize(means, dim=1)
                    cos = means @ means.T
                    cons = cons + (1.0 - cos[torch.triu(torch.ones_like(cos), 1).bool()].mean())
                    cnt += 1
            loss = ce + 0.5 * cons / max(1, cnt)
            opt.zero_grad(); loss.backward(); opt.step()
            tot += float(loss)
            cons_sum += float(cons / max(1, cnt))
        hist.append({"epoch": ep + 1, "loss": tot / batches, "cons": cons_sum / batches})
        if (ep + 1) % 10 == 0:
            print("epoch %d loss %.3f cons %.3f" % (ep + 1, hist[-1]["loss"], hist[-1]["cons"]))
    return hist, round(time.time() - tie, 1)


def eval_model(model, Xtr, ytr, gtr, splits=("11-19", "12-04")):
    model.eval()
    with torch.no_grad():
        eall = cn.embedding(model, Xtr, DEV)
    proto = {g: np.stack([T.unit(eall[(gtr == g) & (ytr == i)].mean(0)) for i in IDS])
             for g in (0, 1)}
    out = {}
    for name in splits:
        ds = T.load_session(name)
        for n in (1, 4, 8):
            for seg, g in (("S2", 0), ("OUT", 1)):
                d = ds[seg]
                Zall = cn.embedding(model, d["X"], DEV)
                blks = T.block_groups(d, seg, n)
                Zb = np.stack([T.unit(Zall[rows].mean(0)) for rows, _ in blks])
                y = np.array([lab for _, lab in blks])
                S = Zb @ proto[g].T
                pos = y - 1
                corr = IDS[S.argmax(1)] == y
                gen = S[np.arange(len(y)), pos]
                imp = S.copy(); imp[np.arange(len(y)), pos] = -2
                auc, eer = cn.auc_eer(gen, imp.max(1))
                out["%s_%s_N%d" % (name, seg, n)] = {
                    "rank1": float(corr.mean()), "auc": float(auc), "eer": float(eer),
                    "blocks": int(len(y))}
    return out


def patch_raw(Xtr, ytr, gtr, ds, name, n, k=8):
    L = 2048 // k
    def pv(x):
        p = x.reshape(k, L)
        p = p - p.mean(1, keepdims=True)
        return p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
    P = {g: np.stack([np.stack([T.unit(np.stack([pv(x)[j] for x in Xtr[(gtr == g) & (ytr == i)]]).mean(0))
                                for j in range(k)]) for i in IDS]) for g in (0, 1)}
    res = {}
    for seg, g in (("S2", 0), ("OUT", 1)):
        d = ds[seg]
        blks = T.block_groups(d, seg, n)
        scores, ys = [], []
        for rows, lab in blks:
            q = np.stack([pv(x) for x in d["X"][rows]]).mean(0)  # k,L
            q = q / (np.linalg.norm(q, axis=1, keepdims=True) + 1e-12)
            S = np.stack([np.median([q[j] @ P[g][i][j] for j in range(k)]) for i in range(8)])
            scores.append(S); ys.append(lab)
        S = np.stack(scores); y = np.array(ys)
        pos = y - 1
        corr = IDS[S.argmax(1)] == y
        gen = S[np.arange(len(y)), pos]
        imp = S.copy(); imp[np.arange(len(y)), pos] = -2
        auc, eer = cn.auc_eer(gen, imp.max(1))
        res["%s_%s_N%d" % (name, seg, n)] = {"rank1": float(corr.mean()), "auc": float(auc),
                                             "eer": float(eer), "blocks": int(len(y))}
    return res


def patch_feature():
    model = cn.Encoder(64)
    model.load_state_dict(torch.load(os.path.join(OUT, "weights", "puf16_joint_20261206", "model.pt"),
                                     map_location="cpu"))
    model.eval()
    Xtr, ytr, gtr, _ = T.build_train_windows()
    k, step = 8, 16

    def feat(x):
        with torch.no_grad():
            h = model.net[:-1](torch.from_numpy(x).unsqueeze(1).to(DEV)).cpu().numpy()  # B,128,L
        z = np.stack([h[:, :, j * step:(j + 1) * step].mean(2) for j in range(k)], axis=1)  # B,k,128
        return z / (np.linalg.norm(z, axis=2, keepdims=True) + 1e-12)

    Ftr = feat(Xtr)
    P = {g: np.stack([np.stack([T.unit(Ftr[(gtr == g) & (ytr == i), j].mean(0)) for j in range(k)])
                      for i in IDS]) for g in (0, 1)}
    res = {}
    for name in ("11-19", "12-04"):
        ds = T.load_session(name)
        for n in (1, 4, 8):
            for seg, g in (("S2", 0), ("OUT", 1)):
                d = ds[seg]
                blks = T.block_groups(d, seg, n)
                scores, ys = [], []
                for rows, lab in blks:
                    z = feat(d["X"][rows]).mean(0)  # k,128
                    z = z / (np.linalg.norm(z, axis=1, keepdims=True) + 1e-12)
                    S = np.stack([np.median([z[j] @ P[g][i][j] for j in range(k)]) for i in range(8)])
                    scores.append(S); ys.append(lab)
                S = np.stack(scores); y = np.array(ys)
                pos = y - 1
                corr = IDS[S.argmax(1)] == y
                gen = S[np.arange(len(y)), pos]
                imp = S.copy(); imp[np.arange(len(y)), pos] = -2
                auc, eer = cn.auc_eer(gen, imp.max(1))
                res["%s_%s_N%d" % (name, seg, n)] = {"rank1": float(corr.mean()), "auc": float(auc),
                                                     "eer": float(eer), "blocks": int(len(y))}
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--variant", required=True, choices=["attn", "stats", "patch"])
    ap.add_argument("--out", default=os.path.join(OUT, "pooling_ablation_20261206.json"))
    args = ap.parse_args()
    torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
    res = {"variant": args.variant}
    if args.variant in ("attn", "stats"):
        Xtr, ytr, gtr, str_ = T.build_train_windows()
        model = EncAttn() if args.variant == "attn" else EncStats()
        hist, secs = train_encoder(model, Xtr, ytr, gtr, str_)
        wdir = os.path.join(OUT, "weights", "puf16_%s_20261206" % args.variant)
        os.makedirs(wdir, exist_ok=True)
        torch.save(model.state_dict(), os.path.join(wdir, "model.pt"))
        res.update({"history": hist, "train_seconds": secs,
                    "eval": eval_model(model, Xtr, ytr, gtr)})
    else:
        Xtr, ytr, gtr, _ = T.build_train_windows()
        ds19, ds04 = T.load_session("11-19"), T.load_session("12-04")
        res["raw_patch"] = {}
        for n in (1, 4, 8):
            res["raw_patch"].update(patch_raw(Xtr, ytr, gtr, ds19, "11-19", n))
            res["raw_patch"].update(patch_raw(Xtr, ytr, gtr, ds04, "12-04", n))
        res["cnn_feature_patch"] = patch_feature()
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(res, f, ensure_ascii=False, indent=2)
    print("写出", args.out)


if __name__ == "__main__":
    main()
