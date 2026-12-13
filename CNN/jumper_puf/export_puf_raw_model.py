# -*- coding: utf-8 -*-
"""导出 raw patch 产品模型（detection）：8 身份 × 8 patch × 256 点。

数据：12-01 全部 0% 不重叠窗；原型 = 同身份所有窗的 patch 向量均值，逐 patch L2 归一化。
阈值：E4 OUT_patch_N8 的 0.1123（12-01 留一路由标定，provisional）。
"""
from __future__ import annotations

import argparse
import base64
import json
import os
import sys

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
import window_overlap_eval as W

OUT = os.path.join(PROJECT, "products", "detection", "config", "puf_apc_raw_v1.json")
E4 = os.path.join(PROJECT, "CNN", "runs", "jumper_puf", "e4_threshold_20261207.json")
IDS = ["L-%02d" % i for i in range(1, 9)]


def condition_prototypes(data):
    """schema v2：按 IN 路由存条件原型；每个条件含该路由下的全部 Out 身份。"""
    q = data["0"]["OUT"]
    conditions = {}
    for ic in range(1, 9):
        entry_ids, entry_protos = [], []
        for j, identity in enumerate(IDS, 1):
            mask = (q["out"] == j) & (q["in"] == ic)
            if not np.any(mask):
                continue
            p = q["patch"][mask].mean(0)
            p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
            entry_ids.append(identity)
            entry_protos.append(base64.b64encode(p.astype("<f4").tobytes()).decode("ascii"))
        if entry_ids:
            conditions["in:%d" % ic] = {"ids": entry_ids, "prototypes": entry_protos}
    return conditions


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--conditions", choices=("none", "in"), default="none",
                        help="in = 导出 schema v2 按 IN 路由条件原型")
    parser.add_argument("--out", default=OUT, help="输出路径；条件模型不得写 v1 产品路径")
    args = parser.parse_args()
    if args.conditions != "none" and os.path.abspath(args.out) == os.path.abspath(OUT):
        raise SystemExit("条件模型不能写入 v1 产品路径；请用 --out 指定研究路径")

    data = W.load_session("12-01")
    q = data["0"]["OUT"]
    e4 = json.load(open(E4, encoding="utf-8"))
    theta = float(e4["OUT_patch_N8"]["theta"])

    protos = []
    for j in range(1, 9):
        p = q["patch"][q["out"] == j].mean(0)  # 8 x 256
        p = p / (np.linalg.norm(p, axis=1, keepdims=True) + 1e-12)
        protos.append(base64.b64encode(p.astype("<f4").tobytes()).decode("ascii"))

    model = {
        "version": "puf_apc_raw_v2" if args.conditions != "none" else "puf_apc_raw_v1",
        "created": "2026-12-08",
        "representation": "raw_patch",
        "input_points": 2048,
        "patch_points": 256,
        "patches": 8,
        "threshold": theta,
        "threshold_status": "point estimates pass; per-route n=256/64; product-unit FNIR 0/72; synthetic open-set FMR 0/256; Gate 3 not certified",
        "sample_n": 8,
        "calibration": "12-01 leave-one-route-out; L3 product protocol 2026-12-08",
        "calibration_source": "CNN/runs/jumper_puf/e4_product_protocol_20261208.json; CNN/runs/jumper_puf/gate3_open_set_20261208.json",
        "ids": IDS,
        "anchors": {
            "p8": [10.80, 12.75],
            "p7": [9.75, 10.55],
            "guard_mm": 5.0,
            "near_guard_mm": 5.0,
            "points": 2048,
            "window_mode": "non_overlap",
        },
        "prototypes": protos,
    }
    if args.conditions == "in":
        model["schema_version"] = 2
        model["conditions"] = condition_prototypes(data)
        model["condition_note"] = "in route; 12-01 4 rounds; per-identity fallback to global"
        model["calibration"] += "; conditions=in"

    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(model, f, ensure_ascii=False, indent=1)
    print("saved", args.out, os.path.getsize(args.out), "bytes")
    print("theta", theta, "ids", len(IDS), "patches", 8, "patch_points", 256,
          "conditions", len(model.get("conditions", {})))


if __name__ == "__main__":
    main()
