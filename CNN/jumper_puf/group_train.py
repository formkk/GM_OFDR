# -*- coding: utf-8 -*-
"""方案 1+2 对照：输入侧帧平均（1）与跨会话/跨轮分层采样（2）。

问题：现行配方训练看单帧、测试用"嵌入后平均"，且每步每身份随机取帧，
batch-hard 的最难负样本大概率来自同轮不同路由——梯度把身份信息当噪声推开。

数据：C-01-U ~ C-08-U 两个会话的 OUT 窗（A 重插前 / B 重插后，各 4096 窗，
每身份每轮 128 窗）。训练用两会话轮 1~2（8 类），查询用两会话轮 3~4。

四变体（同初始化 pretrain_v2.pt、同损失、同扰动、同步数）：
  V0 baseline   单帧，不分层（现行配方）
  V1 avg        同 (会话,轮) 内 k 帧均值作输入
  V2 strat      单帧，但每步每身份从 4 个 (会话,轮) 各取 1 帧
  V3 both       每个 (会话,轮) 取 k 帧均值，四种各一个

评估：嵌入 k 帧平均后的 rank-1（k=1/2/4/8/32），A/B 两侧，机会 0.125。

用法：
    python group_train.py --variants V0,V1,V2,V3 --seeds 3 --steps 1200
输出：CNN/runs/jumper_puf/group_train.json
"""

from __future__ import annotations

import argparse
import json
import os
import time

import numpy as np
import torch
import torch.nn.functional as F

import dataset as D
import train_edcnn as T
from finetune import make_model

CAP = os.path.join(D.PROJECT, "devices", "yinxun2", "capture")
SETS = {"A": "jumper_windows_C01U_C08U_20261118",
        "B": "jumper_windows_C01U_C08U_rep_20261119"}
OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")
INIT = os.path.join(OUT, "pretrain_v2.pt")
IDS = list(range(1, 9))
KS = (1, 2, 4, 8, 32)
GROUP_CODES = [sid * 10 + r for sid, _ in enumerate(("A", "B")) for r in (1, 2)]


def load_out(root):
    b = D.load(root=root)
    m = b.seg == "OUT"
    return D.Bundle(X=b.X[m], seg=b.seg[m], session=b.session[m], ident=b.ident[m],
                    window=b.window[m], round=b.round[m], frame=b.frame[m], group=b.group[m])


def query_bundle(b):
    """轮 1~2 作注册（session 0），轮 3~4 作查询（session 1）。"""
    return D.Bundle(X=b.X, seg=b.seg,
                    session=(b.round > 2).astype(np.int64), ident=b.ident,
                    window=b.window, round=b.round, frame=b.frame, group=b.group)


def batch_indices(id_tr, set_tr, rd_tr, variant, kavg, rng):
    """返回 (窗口序号数组, 每样本的身份序号)。"""
    flat_group = np.asarray([sid * 10 + r for sid, r in zip(set_tr, rd_tr)], dtype=np.int64)
    picks, labels = [], []
    for n, i in enumerate(IDS):
        idx = np.flatnonzero(id_tr == i)
        if variant in ("V0", "V1"):
            if variant == "V0":
                picks.append(rng.choice(idx, 6, replace=False)[:, None])
            else:
                sel = []
                for _ in range(6):
                    g = flat_group[rng.integers(len(idx))]
                    pool = idx[flat_group[idx] == g]
                    sel.append(rng.choice(pool, kavg, replace=False)[None, :])
                picks.append(np.concatenate(sel, 0))
            labels.append(np.full(6, n))
        else:
            sel = []
            for g in GROUP_CODES:
                pool = idx[flat_group[idx] == g]
                sel.append(rng.choice(pool, 1 if variant == "V2" else kavg,
                                      replace=False)[None, :])
            picks.append(np.concatenate(sel, 0))
            labels.append(np.full(4, n))
    return np.concatenate(picks), np.concatenate(labels)


@torch.no_grad()
def build_prototypes(model, Xtr, id_tr, flat_group, kavg, rng, device, per_group=4):
    """每身份原型 = 各 (会话,轮) 的 k 帧均值窗口嵌入的平均方向。"""
    model.eval()
    protos = []
    for i in IDS:
        idx = np.flatnonzero(id_tr == i)
        vecs = []
        for g in GROUP_CODES:
            pool = idx[flat_group[idx] == g]
            for _ in range(per_group):
                vecs.append(Xtr[rng.choice(pool, kavg, replace=False)].mean(0))
        xb = torch.from_numpy(np.stack(vecs)).unsqueeze(1).to(device)
        protos.append(F.normalize(model(xb).mean(0), dim=0))
    model.train()
    return torch.stack(protos)


def train_variant(Xtr, id_tr, set_tr, rd_tr, variant, steps, seed, device, kavg, lr=1e-3,
                  head="centers", momentum=0.9):
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    device = torch.device(device)
    model = make_model(INIT, "base", device)
    flat_group = np.asarray([sid * 10 + r for sid, r in zip(set_tr, rd_tr)], dtype=np.int64)
    protos = None
    if head == "proto":
        protos = build_prototypes(model, Xtr, id_tr, flat_group, kavg, rng, device)
        centers = None
        opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    else:
        centers = torch.nn.Parameter(torch.randn(len(IDS), 96, device=device))
        opt = torch.optim.AdamW(list(model.parameters()) + [centers], lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=lr * 0.1)
    model.train()
    t0 = time.time()
    for step in range(steps):
        picks, labels = batch_indices(id_tr, set_tr, rd_tr, variant, kavg, rng)
        xb = torch.from_numpy(Xtr[picks].mean(1) if picks.shape[1] > 1 else Xtr[picks[:, 0]])
        xb = xb.unsqueeze(1)
        xb = T.augment(xb, rng).to(device)
        yb = torch.from_numpy(labels).long().to(device)
        e = model(xb)
        if protos is not None:
            logits = 16.0 * (e @ protos.t())
            with torch.no_grad():
                rows = []
                for n in range(len(IDS)):
                    msk = yb == n
                    if bool(msk.any()):
                        c = F.normalize(e[msk].mean(0), dim=0)
                        rows.append(F.normalize((1.0 - momentum) * protos[n] + momentum * c,
                                                dim=0))
                    else:
                        rows.append(protos[n])
                protos = torch.stack(rows)
        else:
            logits = 16.0 * (e @ centers.t())
        loss = T.batch_hard_triplet(e, yb) + 0.5 * F.cross_entropy(logits, yb)
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
    model.eval()
    return model, loss.item(), time.time() - t0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--variants", default="V0,V1,V2,V3")
    ap.add_argument("--seeds", type=int, default=3)
    ap.add_argument("--steps", type=int, default=1200)
    ap.add_argument("--kavg", type=int, default=8)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--head", choices=("centers", "proto"), default="centers",
                    help="centers=可学习随机簇心（现行）；proto=跨会话 k 帧均值嵌入初始化 + EMA")
    ap.add_argument("--momentum", type=float, default=0.9, help="proto 头的 EMA 更新系数")
    ap.add_argument("--out", default="group_train.json")
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    sets = {n: load_out(os.path.join(CAP, d)) for n, d in SETS.items()}
    train_sel = {n: np.flatnonzero(b.round <= 2) for n, b in sets.items()}
    Xtr = np.concatenate([sets[n].X[train_sel[n]] for n in ("A", "B")])
    id_tr = np.concatenate([sets[n].ident[train_sel[n]] for n in ("A", "B")])
    set_tr = np.concatenate([np.full(len(train_sel[n]), s) for s, n in enumerate(("A", "B"))])
    rd_tr = np.concatenate([sets[n].round[train_sel[n]] for n in ("A", "B")])
    qb = {n: query_bundle(b) for n, b in sets.items()}
    print("训练 %d 窗（A %d / B %d），查询 A %d / B %d，kavg=%d，步数 %d，seed 数 %d"
          % (len(Xtr), len(train_sel["A"]), len(train_sel["B"]),
             int((qb["A"].session == 1).sum()), int((qb["B"].session == 1).sum()),
             args.kavg, args.steps, args.seeds))

    result = {}
    for variant in [v.strip() for v in args.variants.split(",") if v.strip()]:
        rows = []
        for s in range(args.seeds):
            model, loss, secs = train_variant(Xtr, id_tr, set_tr, rd_tr, variant, args.steps,
                                              seed=s, device=args.device, kavg=args.kavg,
                                              lr=args.lr, head=args.head,
                                              momentum=args.momentum)
            cur = {"seed": s, "loss": loss, "secs": secs}
            for n in ("A", "B"):
                ev = T.evaluate(model, qb[n], "OUT", IDS, ks=KS, trials=8)
                cur[n] = {r["k"]: r["rank1"] for r in ev}
            rows.append(cur)
            print("  %s seed%d loss=%.3f A %s | B %s" % (
                variant, s, loss,
                " ".join("k%d %.3f" % (k, cur["A"][k]) for k in KS),
                " ".join("k%d %.3f" % (k, cur["B"][k]) for k in KS)))
        avg = {}
        for n in ("A", "B"):
            avg[n] = {k: float(np.mean([r[n][k] for r in rows])) for k in KS}
        avg_all = {k: float(np.mean([r[n][k] for r in rows for n in ("A", "B")])) for k in KS}
        result[variant] = {"runs": rows, "mean_A": avg["A"], "mean_B": avg["B"],
                           "mean_AB": avg_all}
        print("%-4s 均值 A %s | B %s" % (
            variant, " ".join("k%d %.3f" % (k, avg["A"][k]) for k in KS),
            " ".join("k%d %.3f" % (k, avg["B"][k]) for k in KS)))

    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, args.out)
    with open(path, "w", encoding="utf-8") as f:
        json.dump({"steps": args.steps, "kavg": args.kavg, "lr": args.lr,
                   "seeds": args.seeds, "init": INIT, "chance": 1.0 / len(IDS),
                   "head": args.head, "momentum": args.momentum,
                   "train": "两会话轮 1~2", "query": "两会话轮 3~4",
                   "variants": result}, f, ensure_ascii=False, indent=2)
    print("写出", path)


if __name__ == "__main__":
    main()
