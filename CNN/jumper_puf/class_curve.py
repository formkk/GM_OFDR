# -*- coding: utf-8 -*-
"""训练身份数 → 跨轮可迁移性：固定留出身份，扫描训练身份数 2..7。

回答"增加物理样品数量是否改善"：口径与 §15 完全一致（轮 1~2 注册 / 轮 3~4 查询、
8 帧嵌入平均、轻扰动），只改训练身份数。留出身份 8 同时用于未知检测 AUC。
输出：CNN/runs/jumper_puf/class_curve.json
"""

from __future__ import annotations

import argparse
import json
import os

import torch

import dataset as D
import finetune as F
import train_edcnn as T

IDS = list(range(1, 9))
OUT = os.path.join(D.PROJECT, "CNN", "runs", "jumper_puf")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--steps", type=int, default=600)
    ap.add_argument("--held-out", type=int, default=8)
    ap.add_argument("--counts", default="2,3,4,5,6,7")
    args = ap.parse_args()

    torch.set_num_threads(max(1, os.cpu_count() // 2))
    b = F.load_bundle()
    res = {}
    for n in [int(x) for x in args.counts.split(",")]:
        ids = [i for i in IDS if i != args.held_out][:n]
        model = F.finetune(b, ids, args.steps, 6, seed=100 + n, lr=1e-3,
                           init_path=F.INIT, aug="light", pool=8, backbone="base")
        rows = T.evaluate(model, b, "OUT", ids, ks=(1, 2, 4, 8, 32),
                          unknown=args.held_out, trials=8)
        res[n] = {r["k"]: {"rank1": r["rank1"], "chance": r["chance"],
                           "auc": r.get("auc")} for r in rows}
        print("n=%d  " % n + "  ".join("k=%d r1=%.3f auc=%.3f" % (k, v["rank1"], v["auc"])
                                       for k, v in res[n].items()))

    path = os.path.join(OUT, "class_curve.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(res, f, ensure_ascii=False, indent=2)
    print("写出", path)


if __name__ == "__main__":
    main()
