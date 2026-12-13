# -*- coding: utf-8 -*-
"""步 2：浩恒 + 映讯 双域无标签预训练（扰动仿真增强），冻结编码器评估。

按 2026-11-18 裁定：方法固定为 EDCNN，不再论证是否使用深度学习。
本步只回答一个问题——双域无标签预训练能否让编码器学到"抑制随机衰落、保留本征纹理"的表征。

目标：SimCLR 式不变性对比（NT-Xent）。同一窗口的两份扰动视图互为正对，
批内其余样本为负对；正对标签来自"同一窗口"，不使用任何身份标签。
扰动档对齐 §7 A 档：增益、偏置、基线斜率、±64 点平移、高斯噪声、局部衰落凹陷。

评估（与 §12/§13 同协议）：
  8 折留一跳线，训练只用 7 个映讯身份的无标签窗口（浩恒域全量参与，与身份无关）；
  报已知类 rank-1 与留出身份 AUC，k=1/2/4/8/32。

用法：
    python pretrain2.py --folds 8 --steps 700 --final-steps 1200
输出：CNN/runs/jumper_puf/pretrain_v2.json + pretrain_v2.pt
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

OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")
LGA50_DIR = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf", "lga50_windows_20261113")
ID_ORDER = list(range(1, 9))


def augment_v2(xb, rng):
    """扰动仿真 A 档：保内容、改测量条件。xb: (B,1,L) tensor。"""
    out = []
    L = xb.shape[-1]
    for i in range(xb.shape[0]):
        v = xb[i, 0].numpy().astype(np.float64)
        v = np.roll(v, int(rng.integers(-64, 65)))
        v *= float(np.exp(rng.uniform(np.log(0.75), np.log(1.3))))     # 增益
        v += float(rng.uniform(-0.4, 0.4))                              # 偏置
        v += float(rng.uniform(-0.4, 0.4)) * np.linspace(-1.0, 1.0, L)   # 基线斜率
        if rng.random() < 0.7:                                          # 局部衰落凹陷
            ln = int(rng.integers(128, 513))
            s = int(rng.integers(0, L - ln))
            taper = min(32, ln // 4)
            env = np.ones(ln)
            env[:taper] = np.linspace(1.0, 0.0, taper)
            env[-taper:] = np.linspace(0.0, 1.0, taper)
            v[s:s + ln] *= (1.0 - env * (1.0 - float(rng.uniform(0.2, 1.0))))
        v += rng.normal(0.0, 0.6, L)                                    # 噪声
        v -= v.mean()
        n = np.linalg.norm(v)
        v = v / n if n > 0 else v
        out.append(torch.from_numpy(v.astype(np.float32)))
    return torch.stack(out).unsqueeze(1)


def nt_xent(z, tau=0.1):
    n = z.shape[0] // 2
    sim = z @ z.t() / tau
    sim.fill_diagonal_(-1e9)
    target = torch.cat([torch.arange(n, 2 * n), torch.arange(0, n)]).to(z.device)
    return F.cross_entropy(sim, target)


def pretrain(model, domains, steps, per_domain, seed, lr=1e-3, log=False, device="cpu"):
    """domains: [(X, idx_pool)] 列表，每步各域等量取样。"""
    torch.manual_seed(seed)
    rng = np.random.default_rng(seed)
    device = torch.device(device)
    model = (model or T.EDCNN()).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=steps, eta_min=1e-4)
    model.train()
    t0 = time.time()
    for step in range(steps):
        picks = [rng.choice(pool, min(per_domain, len(pool)), replace=False)
                 for _, pool in domains]
        X = np.concatenate([domains[d][0][picks[d]] for d in range(len(domains))])
        xb1 = augment_v2(torch.from_numpy(X).unsqueeze(1), rng).to(device)
        xb2 = augment_v2(torch.from_numpy(X).unsqueeze(1), rng).to(device)
        z = model(torch.cat([xb1, xb2]))
        loss = nt_xent(z)
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if log and (step + 1) % 200 == 0:
            print("    step %d/%d loss=%.4f  %.0fs" % (step + 1, steps, loss.item(),
                                                       time.time() - t0))
    model.eval()
    return model


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--folds", type=int, default=8)
    ap.add_argument("--steps", type=int, default=700)
    ap.add_argument("--final-steps", type=int, default=1200)
    ap.add_argument("--per-domain", type=int, default=24)
    ap.add_argument("--lr", type=float, default=1e-3)
    ap.add_argument("--device", default="cuda" if torch.cuda.is_available() else "cpu")
    args = ap.parse_args()

    os.makedirs(OUT, exist_ok=True)
    torch.set_num_threads(max(1, os.cpu_count() // 2))
    yx = D.load()
    lga = D.load(root=LGA50_DIR)
    lga_split = D.Bundle(X=lga.X, seg=lga.seg, session=lga.frame % 2, ident=lga.ident,
                         window=lga.window, round=lga.round, frame=lga.frame, group=lga.group)
    print("映讯 %d 窗口（S2 %d / OUT %d），浩恒 %d 窗口（S2 %d / OUT %d）"
          % (len(yx.X), int((yx.seg == "S2").sum()), int((yx.seg == "OUT").sum()),
             len(lga.X), int((lga.seg == "S2").sum()), int((lga.seg == "OUT").sum())))

    lga_pool = np.arange(len(lga.X))
    folds = []
    t0 = time.time()
    for h in ID_ORDER[:args.folds]:
        train_ids = [i for i in ID_ORDER if i != h]
        yx_pool = np.flatnonzero(np.isin(yx.ident, train_ids))
        model = pretrain(None, [(yx.X, yx_pool), (lga.X, lga_pool)], args.steps,
                         args.per_domain, seed=h, lr=args.lr, log=True, device=args.device)
        rows = T.evaluate(model, yx, "S2", train_ids, ks=(1, 2, 4, 8, 32), unknown=h, trials=8)
        folds.append({"held_out": h, "known": rows})
        print("  fold %d：留出 id=%d  " % (len(folds), h) +
              "  ".join("k=%d r1=%.3f auc=%.3f" % (r["k"], r["rank1"],
                                                   r.get("auc", float("nan"))) for r in rows)
              + "  %.0fs" % (time.time() - t0))

    print("\n全量预训练…")
    final = pretrain(None, [(yx.X, np.arange(len(yx.X))), (lga.X, lga_pool)],
                     args.final_steps, args.per_domain, seed=321, lr=args.lr, log=True,
                     device=args.device)
    torch.save({"state_dict": {k: v.detach().cpu() for k, v in final.state_dict().items()},
                "objective": "invariance",
                "domains": ["yinxun", "lga50"], "steps": args.final_steps},
               os.path.join(OUT, "pretrain_v2.pt"))

    final_rows = {}
    for name, b, seg, ids in (("映讯 S2", yx, "S2", ID_ORDER),
                              ("映讯 OUT 2 m", yx, "OUT", [5, 6, 7, 8]),
                              ("映讯 OUT 1 m", yx, "OUT", [1, 2, 3, 4]),
                              ("浩恒 S2", lga_split, "S2", ID_ORDER),
                              ("浩恒 OUT", lga_split, "OUT", ID_ORDER)):
        rows = T.evaluate(final, b, seg, ids)
        final_rows[name] = rows
        print("  %-14s " % name + "  ".join("k=%d r1=%.3f" % (r["k"], r["rank1"])
                                           for r in rows))

    agg = {}
    for k in (1, 2, 4, 8, 32):
        vals = [r["rank1"] for f in folds for r in f["known"] if r["k"] == k]
        aucs = [r.get("auc") for f in folds for r in f["known"] if r["k"] == k]
        if vals:
            agg[k] = {"rank1": float(np.mean(vals)), "auc": float(np.nanmean(aucs))}
    print("\n8 折均值：" + "  ".join("k=%d r1=%.3f auc=%.3f" % (k, v["rank1"], v["auc"])
                                 for k, v in agg.items()))

    with open(os.path.join(OUT, "pretrain_v2.json"), "w", encoding="utf-8") as f:
        json.dump({"objective": "invariance", "steps": args.steps,
                   "final_steps": args.final_steps, "per_domain": args.per_domain,
                   "folds": folds, "cv_mean": agg, "final": final_rows},
                  f, ensure_ascii=False, indent=2)
    print("写出", os.path.join(OUT, "pretrain_v2.json"))


if __name__ == "__main__":
    main()
