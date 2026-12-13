# -*- coding: utf-8 -*-
"""步 3：用 C-01-U ~ C-08-U 带标签数据微调 EDCNN（初始化 pretrain_v2.pt）。

数据：devices/yinxun2/capture/jumper_windows_C01U_C08U_20261118（OUT 侧 8 类，每类 512 窗）
划分：轮 1~2 注册、轮 3~4 查询（同会话内按时间分离，避免同帧泄漏）
协议：8 折留一身份；每折用 7 个身份微调，留出身份作未知检测
对照：同一划分下冻结的 pretrain_v2（零样本）

用法：
    python finetune.py --folds 8 --steps 400 --lr 3e-4
输出：CNN/runs/jumper_puf/finetune_c01u_c08u.json + finetune_c01u_c08u.pt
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
from pretrain2 import augment_v2

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")
DATA = os.path.join(D.PROJECT, "devices", "yinxun2", "capture",
                    "jumper_windows_C01U_C08U_20261118")
INIT = os.path.join(OUT, "pretrain_v2.pt")
IDS = list(range(1, 9))


def load_bundle(register_rounds=(1, 2)):
    b = D.load(root=DATA)
    m = b.seg == "OUT"
    session = np.isin(b.round[m], register_rounds).astype(np.int64)
    return D.Bundle(X=b.X[m], seg=b.seg[m], session=1 - session,
                    ident=b.ident[m], window=b.window[m], round=b.round[m],
                    frame=b.frame[m], group=b.group[m])


def make_model(init_path=None, backbone="base", device="cpu"):
    if backbone == "wide":
        from edcnn_wide import EDCNNWide
        return EDCNNWide().to(device)
    model = T.EDCNN()
    if init_path and os.path.isfile(init_path):
        model.load_state_dict(torch.load(init_path, map_location="cpu")["state_dict"])
    return model.to(device)


def finetune(b, ids, steps, k, seed, lr, init_path, aug="light", pool=1, backbone="base",
             log=False, device="cpu"):
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    device = torch.device(device)
    model = make_model(init_path, backbone, device)
    centers = torch.nn.Parameter(torch.randn(len(ids), 96, device=device))
    opt = torch.optim.AdamW(list(model.parameters()) + [centers], lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=lr * 0.1)
    pools = {i: np.flatnonzero((b.ident == i) & (b.session == 0)) for i in ids}
    model.train()
    t0 = time.time()
    for step in range(steps):
        if pool > 1:
            pick = np.stack([rng.choice(pools[i], pool, replace=False) for i in ids])
            xb = torch.from_numpy(b.X[pick].reshape(-1, D.NPTS)).unsqueeze(1)
            xb = augment_v2(xb, rng) if aug == "strong" else T.augment(xb, rng)
            e = F.normalize(model(xb.to(device)).reshape(len(ids), pool, -1).mean(1), dim=1)
            yb = torch.arange(len(ids), device=device).long()
        else:
            pick = np.concatenate([rng.choice(pools[i], k, replace=False) for i in ids])
            xb = torch.from_numpy(b.X[pick]).unsqueeze(1)
            xb = augment_v2(xb, rng) if aug == "strong" else T.augment(xb, rng)
            yb = torch.from_numpy(np.concatenate([np.full(k, n) for n in range(len(ids))])).long()
            e = model(xb.to(device))
            yb = yb.to(device)
        loss = T.batch_hard_triplet(e, yb) + 0.5 * F.cross_entropy(16.0 * (e @ centers.t()), yb)
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 100 == 0:
            print("    step %d/%d loss=%.4f  %.0fs" % (step + 1, steps, loss.item(),
                                                       time.time() - t0))
    model.eval()
    return model


def train_geometry(b, steps, lr, init_path, backbone="base", groups=16, frames=8,
                   log=False, device="cpu"):
    """几何蒸馏：让嵌入空间的余弦矩阵复现原始窗口（多帧平均后）的余弦矩阵。

    两个要点，都是被 §15.7 的退化解逼出来的：
      1. 目标用 **多帧平均窗口**——单帧对的余弦均值≈0、标准差仅 0.027，直接回归
         退化解（嵌入互近正交）就能把 MSE 压到 0.012，与信号无关；
      2. 两边都按各自标准差标准化后再算 MSE——否则尺度天然较大的嵌入侧主导损失。
    不使用身份标签。
    """
    torch.manual_seed(0)
    rng = np.random.default_rng(0)
    device = torch.device(device)
    model = make_model(init_path, backbone, device)
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=lr * 0.1)
    pool = np.flatnonzero(b.session == 0)
    off = ~torch.eye(groups, dtype=torch.bool).to(device)
    model.train()
    t0 = time.time()
    for step in range(steps):
        pick = np.stack([rng.choice(pool, frames, replace=False) for _ in range(groups)])
        flat = pick.reshape(-1)
        xg = b.X[flat].astype(np.float64).reshape(groups, frames, D.NPTS).mean(1)
        xg -= xg.mean(1, keepdims=True)
        xg /= np.linalg.norm(xg, axis=1, keepdims=True) + 1e-12
        tgt = torch.from_numpy((xg @ xg.T).astype(np.float32))[off].to(device)
        e = model(torch.from_numpy(b.X[flat]).unsqueeze(1).to(device))
        eg = F.normalize(e.reshape(groups, frames, -1).mean(1), dim=1)
        pred = (eg @ eg.t())[off]
        loss = F.mse_loss((pred - pred.mean()) / (pred.std() + 1e-6),
                          (tgt - tgt.mean()) / (tgt.std() + 1e-6))
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 200 == 0:
            print("    step %d/%d zmse=%.4f  %.0fs" % (step + 1, steps, loss.item(),
                                                       time.time() - t0))
    model.eval()
    return model


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--folds", type=int, default=8)
    ap.add_argument("--steps", type=int, default=400)
    ap.add_argument("--final-steps", type=int, default=800)
    ap.add_argument("--k", type=int, default=6)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--aug", choices=("light", "strong"), default="light",
                    help="light=保身份轻扰动（微调默认）；strong=预训练用的强扰动")
    ap.add_argument("--train-pool", type=int, default=1,
                    help="每次训练样本平均的帧数；>1 时按测试口径先平均嵌入再算损失")
    ap.add_argument("--backbone", choices=("base", "wide"), default="base",
                    help="base=EDCNN（全局平均）；wide=EDCNN-Wide（stem 步长 2 + 8 段分段池化，"
                         "不兼容 pretrain_v2 权重）")
    ap.add_argument("--objective", choices=("triplet", "geometry"), default="triplet",
                    help="triplet=身份度量学习（留一身份 CV）；geometry=全带余弦几何蒸馏（不用身份标签）")
    ap.add_argument("--init", default=INIT)
    ap.add_argument("--register-rounds", default="1-2",
                    help="注册（训练）用哪些轮，如 1-2；其余轮作查询。默认 1-2")
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    rounds = []
    for part in args.register_rounds.split(","):
        if "-" in part:
            a, b_ = part.split("-", 1)
            rounds.extend(range(int(a), int(b_) + 1))
        else:
            rounds.append(int(part))
    os.makedirs(OUT, exist_ok=True)
    torch.set_num_threads(max(1, os.cpu_count() // 2))
    b = load_bundle(tuple(rounds))
    tag = "%s_r%s" % (args.backbone, args.register_rounds.replace("-", "").replace(",", ""))
    print("OUT 窗口 %d（注册 %d，查询 %d），身份 %d 类，注册轮 %s，主干 %s"
          % (len(b.X), int((b.session == 0).sum()), int((b.session == 1).sum()),
             len(IDS), args.register_rounds, args.backbone))

    zero = None
    if args.objective == "geometry":
        model = train_geometry(b, args.final_steps, args.lr, args.init, args.backbone,
                               log=True, device=args.device)
        rows = T.evaluate(model, b, "OUT", IDS)
        torch.save({"state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()},
                    "emb": 96, "init": args.init,
                    "backbone": args.backbone, "objective": "geometry",
                    "classes": ["C-%02d-U" % i for i in IDS]},
                   os.path.join(OUT, "finetune_geometry.pt"))
        print("几何蒸馏  " + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"]) for r in rows))
        with open(os.path.join(OUT, "finetune_geometry.json"), "w", encoding="utf-8") as f:
            json.dump({"objective": "geometry", "init": args.init, "lr": args.lr,
                       "steps": args.final_steps, "backbone": args.backbone,
                       "data": DATA,
                       "split": "register rounds %s / query rounds 其余"
                                % args.register_rounds,
                       "final": rows}, f, ensure_ascii=False, indent=2)
        print("写出", os.path.join(OUT, "finetune_geometry.json"))
        return

    if args.backbone == "base":
        frozen = make_model(args.init, args.backbone, args.device)
        zero = T.evaluate(frozen, b, "OUT", IDS, ks=(1, 2, 4, 8, 32))
        print("零样本（冻结）  " + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"]) for r in zero))

    folds = []
    t0 = time.time()
    for h in IDS[:args.folds]:
        train_ids = [i for i in IDS if i != h]
        model = finetune(b, train_ids, args.steps, args.k, seed=h, lr=args.lr,
                         init_path=args.init, aug=args.aug, pool=args.train_pool,
                         backbone=args.backbone, log=True, device=args.device)
        rows = T.evaluate(model, b, "OUT", train_ids, ks=(1, 2, 4, 8, 32), unknown=h, trials=8)
        folds.append({"held_out": h, "known": rows})
        print("  fold %d：留出 id=%d  " % (len(folds), h) +
              "  ".join("k=%d r1=%.3f auc=%.3f" % (r["k"], r["rank1"],
                                                   r.get("auc", float("nan"))) for r in rows)
              + "  %.0fs" % (time.time() - t0))

    print("\n8 类全量微调…")
    final = finetune(b, IDS, args.final_steps, args.k, seed=123, lr=args.lr,
                     init_path=args.init, aug=args.aug, pool=args.train_pool,
                     backbone=args.backbone, log=True, device=args.device)
    torch.save({"state_dict": {k: v.detach().cpu() for k, v in final.state_dict().items()},
                "emb": 96, "init": args.init,
                "backbone": args.backbone,
                "classes": ["C-%02d-U" % i for i in IDS]},
               os.path.join(OUT, "finetune_%s.pt" % tag))
    full = T.evaluate(final, b, "OUT", IDS, ks=(1, 2, 4, 8, 32))
    print("全量模型（8 类）  " + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"]) for r in full))

    agg = {}
    for k in (1, 2, 4, 8, 32):
        vals = [r["rank1"] for f in folds for r in f["known"] if r["k"] == k]
        aucs = [r.get("auc") for f in folds for r in f["known"] if r["k"] == k]
        if vals:
            agg[k] = {"rank1": float(np.mean(vals)), "auc": float(np.nanmean(aucs))}
    print("\n8 折均值：" + "  ".join("k=%d r1=%.3f auc=%.3f" % (k, v["rank1"], v["auc"])
                                 for k, v in agg.items()))

    with open(os.path.join(OUT, "finetune_%s.json" % tag), "w",
              encoding="utf-8") as f:
        json.dump({"init": args.init, "steps": args.steps, "final_steps": args.final_steps,
                   "lr": args.lr, "pk_k": args.k, "aug": args.aug,
                   "train_pool": args.train_pool, "backbone": args.backbone,
                   "data": DATA,
                   "split": "register rounds %s / query rounds 其余" % args.register_rounds,
                   "zero_shot": zero, "folds": folds, "cv_mean": agg, "final": full},
                  f, ensure_ascii=False, indent=2)
    print("写出", os.path.join(OUT, "finetune_%s.json" % tag))


if __name__ == "__main__":
    main()
