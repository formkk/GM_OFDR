# -*- coding: utf-8 -*-
"""1D-CNN 前端实验：轮 1-2 训练，轮 3-4 测试，看单帧（4 段）嵌入的 AUC 能否超过余弦基线。

与 baseline_session.py 严格同口径：同样本、同划分、同分数定义（余弦）、同样对抽样。
唯一差别：分数用 1D-CNN 嵌入的余弦，而不是原始块余弦。
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F


def auc_eer(genuine, impostor):
    g = np.asarray(genuine, dtype=np.float64)
    i = np.asarray(impostor, dtype=np.float64)
    if len(g) == 0 or len(i) == 0:
        return float("nan"), float("nan")
    scores = np.concatenate([g, i])
    labels = np.concatenate([np.ones(len(g)), np.zeros(len(i))])
    order = np.argsort(scores, kind="mergesort")
    ranks = np.empty(len(scores), dtype=np.float64)
    ranks[order] = np.arange(1, len(scores) + 1)
    n1, n0 = len(g), len(i)
    auc = (ranks[labels == 1].sum() - n1 * (n1 + 1) / 2.0) / (n1 * n0)
    order = np.argsort(-scores, kind="mergesort")
    lab = labels[order]
    tpr = np.cumsum(lab) / n1
    fpr = np.cumsum(1 - lab) / n0
    gap = tpr + fpr - 1.0
    idx = int(np.argmax(gap >= 0.0))
    if idx > 0 and gap[idx] != gap[idx - 1]:
        w = gap[idx - 1] / (gap[idx - 1] - gap[idx])
        f = fpr[idx - 1] + w * (fpr[idx] - fpr[idx - 1])
        return float(auc), float(f)
    return float(auc), float(fpr[idx])


def load(root, npts):
    by_file = {}
    with open(os.path.join(root, "segments.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["valid"] != "1":
                continue
            by_file.setdefault(r["vector_file"], []).append(r)
    rows = []
    for rel, items in by_file.items():
        arr = np.fromfile(os.path.join(root, rel), dtype="<f4").reshape(-1, npts)
        for r in items:
            rows.append((int(r["round"]), int(r["in_ch"]), int(r["out_ch"]),
                         r["seg_type"], int(r["frame"]), int(r["window"]),
                         arr[int(r["vector_index"])]))
    rows.sort(key=lambda t: (t[0], t[1], t[2], t[3], t[5], t[4]))
    return {
        "X": np.stack([t[6] for t in rows]).astype(np.float32),
        "round": np.array([t[0] for t in rows], dtype=np.int64),
        "in_ch": np.array([t[1] for t in rows], dtype=np.int64),
        "out_ch": np.array([t[2] for t in rows], dtype=np.int64),
        "seg": np.array([t[3] for t in rows]),
        "frame": np.array([t[4] for t in rows], dtype=np.int64),
        "window": np.array([t[5] for t in rows], dtype=np.int64),
    }


class Encoder(nn.Module):
    def __init__(self, dim=64):
        super(Encoder, self).__init__()
        self.net = nn.Sequential(
            nn.Conv1d(1, 32, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(32, 64, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(64, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.Conv1d(128, 128, 9, stride=2, padding=4), nn.GELU(),
            nn.AdaptiveAvgPool1d(1),
        )
        self.fc = nn.Linear(128, dim)

    def forward(self, x):
        z = self.net(x.unsqueeze(1)).squeeze(-1)
        return F.normalize(self.fc(z), dim=1)


def augment(x, rng):
    out = x.clone()
    if rng.random() < 0.5:
        sh = int(rng.integers(-4, 5))
        if sh:
            out = torch.roll(out, shifts=sh, dims=1)
    scale = 0.95 + 0.1 * rng.random()
    out = out * scale
    if rng.random() < 0.5:
        out = out + 0.1 * torch.randn_like(out)
    return out


def embedding(model, X, device, batch=512):
    model.eval()
    outs = []
    with torch.no_grad():
        for s in range(0, len(X), batch):
            b = torch.from_numpy(X[s:s + batch]).to(device)
            outs.append(model(b).cpu().numpy())
    return np.concatenate(outs, axis=0)


def pair_stats(Z, ident, n_pairs, seed):
    rng = np.random.default_rng(seed)
    ids = np.unique(ident)
    by = {i: np.flatnonzero(ident == i) for i in ids}
    gen = []
    per_id = max(1, n_pairs // len(ids))
    for i in ids:
        idx = by[i]
        a = rng.integers(0, len(idx), per_id)
        b = rng.integers(0, len(idx), per_id)
        keep = a != b
        gen.extend((Z[idx[a[keep]]] * Z[idx[b[keep]]]).sum(1).tolist())
    imp = []
    per_pair = max(1, n_pairs // max(1, len(ids) * (len(ids) - 1) // 2))
    for x in range(len(ids)):
        for y in range(x + 1, len(ids)):
            a = rng.choice(by[ids[x]], per_pair)
            b = rng.choice(by[ids[y]], per_pair)
            imp.extend((Z[a] * Z[b]).sum(1).tolist())
    return gen, imp


def rank1(Z, ident, enroll, ks, trials, seed):
    ids = np.unique(ident)
    pools = {i: (np.flatnonzero(enroll & (ident == i)),
                 np.flatnonzero((~enroll) & (ident == i))) for i in ids}
    out = []
    for k in ks:
        rng = np.random.default_rng(seed + k)
        max_trials = min(min(len(a), len(b)) // k for a, b in pools.values())
        t_count = int(min(trials, max_trials))
        if t_count < 1:
            continue
        accs = []
        for _ in range(t_count):
            P = np.stack([Z[rng.choice(pools[i][0], k, replace=False)].mean(0) for i in ids])
            Q = np.stack([Z[rng.choice(pools[i][1], k, replace=False)].mean(0) for i in ids])
            P /= np.linalg.norm(P, axis=1, keepdims=True) + 1e-12
            Q /= np.linalg.norm(Q, axis=1, keepdims=True) + 1e-12
            S = Q @ P.T
            accs.append(float((S.argmax(1) == np.arange(len(ids))).mean()))
        out.append({"k": k, "trials": t_count,
                    "rank1_mean": float(np.mean(accs)), "rank1_std": float(np.std(accs))})
    return out


def run_group(name, X, ident, rnd, seg_mask, args, device):
    enroll = np.isin(rnd, [1, 2])
    tr = seg_mask & enroll
    print("\n== %s 训练块 %d 测试块 %d ==" % (name, int(tr.sum()), int((seg_mask & ~enroll).sum())))

    Xtr = X[tr]
    ytr = ident[tr] - 1
    n_cls = int(ytr.max()) + 1

    model = Encoder(args.dim).to(device)
    head = nn.Linear(args.dim, n_cls).to(device)
    opt = torch.optim.Adam(list(model.parameters()) + list(head.parameters()), lr=args.lr)
    xt = torch.from_numpy(Xtr).to(device)
    yt = torch.from_numpy(ytr).to(device)
    rng = np.random.default_rng(0)
    t0 = time.time()
    for ep in range(args.epochs):
        model.train()
        head.train()
        perm = torch.randperm(len(xt), device=device)
        total = 0.0
        for s in range(0, len(xt), args.batch):
            idx = perm[s:s + args.batch]
            xb = augment(xt[idx], rng)
            yb = yt[idx]
            emb = model(xb)
            loss = F.cross_entropy(head(emb) * args.temp, yb)
            opt.zero_grad()
            loss.backward()
            opt.step()
            total += float(loss) * len(idx)
        if (ep + 1) % 10 == 0:
            print("   epoch %2d  loss %.4f  (%.1f s)" % (ep + 1, total / len(xt), time.time() - t0))

    Z = embedding(model, X[seg_mask], device)
    ident_m = ident[seg_mask]
    enroll_m = enroll[seg_mask]
    gen, imp = pair_stats(Z, ident_m, args.pairs, 11)
    auc, eer = auc_eer(gen, imp)
    r1 = rank1(Z, ident_m, enroll_m, (1, 2, 4, 8, 16), 20, 11)
    print("   单块嵌入：同源中位 %.3f 异源中位 %.3f AUC %.3f EER %.3f"
          % (float(np.median(gen)), float(np.median(imp)), auc, eer))
    for r in r1:
        print("     k=%-2d rank1=%.3f±%.3f" % (r["k"], r["rank1_mean"], r["rank1_std"]))
    return {
        "train_blocks": int(tr.sum()),
        "test_blocks": int((seg_mask & ~enroll).sum()),
        "block_level": {"auc": auc, "eer": eer,
                        "genuine_med": float(np.median(gen)),
                        "impostor_med": float(np.median(imp)),
                        "genuine_p10": float(np.percentile(gen, 10)),
                        "impostor_p90": float(np.percentile(imp, 90))},
        "rank1": r1,
        "train_seconds": round(time.time() - t0, 1),
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--epochs", type=int, default=40)
    ap.add_argument("--batch", type=int, default=256)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--temp", type=float, default=10.0)
    ap.add_argument("--pairs", type=int, default=20000)
    ap.add_argument("--device", default="cuda")
    args = ap.parse_args()

    device = torch.device(args.device if torch.cuda.is_available() or args.device == "cpu" else "cpu")
    print("device", device, "torch", torch.__version__)

    d = load(args.data, args.points)
    print("块数 %d" % len(d["X"]))
    result = {"data": os.path.abspath(args.data), "epochs": args.epochs, "dim": args.dim,
              "groups": {}}
    for name, seg, ident in (
            ("C 连接线 (in_ch 1~8)", "S2", d["in_ch"]),
            ("L 负载线 (out_ch 1~8)", "OUT", d["out_ch"])):
        result["groups"][name] = run_group(name, d["X"], ident, d["round"],
                                           d["seg"] == seg, args, device)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    print("\n写出", args.out)


if __name__ == "__main__":
    main()
