# -*- coding: utf-8 -*-
"""导出 raw patch C#/Python 一致性夹具。

取 12-01 的 in1/out1 前 4 帧 0% 全波形窗，按产品 ScoreRoute 口径
（逐 patch 零均值/单位方差 -> 跨窗平均 -> L2 -> 余弦 -> patch 中位数）
计算 8 个身份分数，写入 tests/fixtures/gmix/puf_raw_validation.json。
"""
from __future__ import annotations

import base64
import json
import os
import sys

import numpy as np

PROJECT = r"C:\Mycode\GM-OFDR"
sys.path.insert(0, os.path.join(PROJECT, "CNN", "jumper_puf"))
import window_overlap_eval as W

MODEL = os.path.join(PROJECT, "products", "detection", "config", "puf_apc_raw_v1.json")
OUT = os.path.join(PROJECT, "tests", "fixtures", "gmix", "puf_raw_validation.json")
PATCHES, POINTS = 8, 256
WINDOWS = 4


def main():
    data = W.load_session("12-01")
    q = data["0"]["OUT"]
    idx = np.where((q["in"] == 1) & (q["out"] == 1))[0]
    idx = sorted(idx, key=lambda i: (int(q["round"][i]), int(q["frame"][i])))
    if len(idx) < WINDOWS:
        raise SystemExit("12-01 in1/out1 窗口不足 %d" % WINDOWS)

    windows = q["full"][idx[:WINDOWS]].astype("<f4")
    windows64 = windows.astype(np.float64)
    patches = windows64.reshape(len(windows64), PATCHES, POINTS)

    sums = np.zeros((PATCHES, POINTS), dtype=np.float64)
    used = 0
    for p in patches:
        mean = p.mean(axis=1, keepdims=True)
        sd = p.std(axis=1, keepdims=True)
        if np.any(sd <= 1e-9):
            continue
        sums += (p - mean) / sd
        used += 1
    if used < WINDOWS:
        raise SystemExit("有效窗不足 %d（实际 %d）" % (WINDOWS, used))

    means = sums / used
    norms = np.linalg.norm(means, axis=1)
    means = means / np.where(norms > 1e-12, norms, 1.0)[:, None]

    with open(MODEL, encoding="utf-8") as f:
        model = json.load(f)
    protos = [np.frombuffer(base64.b64decode(t), dtype="<f4")
              .astype(np.float64).reshape(PATCHES, POINTS) for t in model["prototypes"]]

    scores = []
    for proto in protos:
        values = []
        for k in range(PATCHES):
            if norms[k] <= 1e-12:
                values.append(-1.0)
            else:
                values.append(float(np.clip(means[k] @ proto[k], -1.0, 1.0)))
        scores.append(float(np.median(values)))

    fixture = {
        "model": os.path.basename(MODEL),
        "source": "12-01 in1/out1 first 4 frames, 0% full windows",
        "windows_base64": [base64.b64encode(w.astype("<f4").tobytes()).decode("ascii")
                           for w in windows],
        "scores": scores,
    }
    with open(OUT, "w", encoding="utf-8") as f:
        json.dump(fixture, f, ensure_ascii=False, indent=1)
    print("saved", OUT, os.path.getsize(OUT), "bytes")
    print("used", used, "scores", ["%.6f" % s for s in scores])


if __name__ == "__main__":
    main()
