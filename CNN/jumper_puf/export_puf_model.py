# -*- coding: utf-8 -*-
"""把跳线 PUF 的 PyTorch 权重导出成产品线可读的 JSON（纯 C# 推理用）。

产物：
  products/gmix-lx/config/puf_apc_v1.json   模型：4 层 Conv1d + FC + 8 个原型 + θ
  tests/fixtures/gmix/puf_validation.json   验证夹具：轮 3 IN1/OUT1 一帧 4 窗 + Python 嵌入/分数

口径与 mvp_replay.py 一致：
  - 原型：轮 1-2、OUT 段、out_ch 1~8 的嵌入均值（L2 归一化）；
  - θ：轮 3-4、OUT 段、帧内 4 窗中位数自分数的第 5 百分位。

运行：
  .\\CNN\\.venv\\Scripts\\python.exe CNN/jumper_puf/export_puf_model.py
"""

from __future__ import annotations

import argparse
import base64
import csv
import json
import os
import sys
import time

import numpy as np
import torch

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)

import cnn_denoise as cn  # noqa: E402

DEFAULT_DATA = os.path.join(PROJECT, "devices", "yinxun2", "capture",
                            "jumper_windows_C01_08_L01_08_roll4_20261201")
DEFAULT_WEIGHTS = os.path.join(PROJECT, "CNN", "runs", "jumper_puf", "weights",
                               "mvp_apc1201_20261205", "model.pt")
OUT_MODEL = os.path.join(PROJECT, "products", "gmix-lx", "config", "puf_apc_v1.json")
OUT_FIXTURE = os.path.join(PROJECT, "tests", "fixtures", "gmix", "puf_validation.json")

ANCHORS = {
    "p8": [10.80, 12.75],
    "p7": [9.75, 10.55],
    "guard_mm": 5.0,
    "near_guard_mm": 5.0,
    "windows": 4,
    "points": 2048,
}
IDS = ["L-%02d" % i for i in range(1, 9)]


def b64_f32(values):
    return base64.b64encode(np.asarray(values, dtype="<f4").tobytes()).decode("ascii")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default=DEFAULT_DATA)
    ap.add_argument("--weights", default=DEFAULT_WEIGHTS)
    ap.add_argument("--model-out", default=OUT_MODEL)
    ap.add_argument("--fixture-out", default=OUT_FIXTURE)
    ap.add_argument("--fnir", type=float, default=0.05)
    ap.add_argument("--points", type=int, default=2048)
    ap.add_argument("--dim", type=int, default=64)
    ap.add_argument("--device", default="cpu")
    args = ap.parse_args()

    data = os.path.abspath(args.data)
    weights = os.path.abspath(args.weights)
    if not os.path.isdir(data):
        raise SystemExit("找不到数据集：" + data)
    if not os.path.isfile(weights):
        raise SystemExit("找不到权重：" + weights)

    device = torch.device(args.device)
    model = cn.Encoder(args.dim).to(device)
    state = torch.load(weights, map_location=device)
    model.load_state_dict(state)
    model.eval()

    # 与 cnn_denoise.load 同口径读取窗口块
    d = cn.load(data, args.points)
    seg = d["seg"] == "OUT"
    enroll = np.isin(d["round"], [1, 2])
    calib = np.isin(d["round"], [3, 4])

    tr = seg & enroll
    ya = d["out_ch"][tr]
    print("训练块 %d；标定块 %d" % (int(tr.sum()), int((seg & calib).sum())))

    Ztr = cn.embedding(model, d["X"][tr], device)
    prototypes = np.stack([Ztr[ya == c].mean(0) for c in range(1, 9)])
    prototypes /= (np.linalg.norm(prototypes, axis=1, keepdims=True) + 1e-12)
    prototypes = prototypes.astype(np.float32)

    # θ：轮 3-4 帧内中位数自分数 p5
    mc = seg & calib
    Zc = cn.embedding(model, d["X"][mc], device)
    keys = np.stack([d["round"][mc], d["in_ch"][mc], d["out_ch"][mc], d["frame"][mc]], axis=1)
    uk, inv = np.unique(keys, axis=0, return_inverse=True)
    S = np.stack([np.median(Zc[inv == gi] @ prototypes.T, axis=0) for gi in range(len(uk))])
    self_score = S[np.arange(len(S)), uk[:, 2] - 1]
    theta = float(np.percentile(self_score, args.fnir * 100))
    print("阈值 theta=%.6f（帧 %d，自分数 p%d）" % (theta, len(uk), int(args.fnir * 100)))

    conv = []
    for idx in (0, 2, 4, 6):
        w = state["net.%d.weight" % idx].detach().cpu().numpy().astype(np.float32)
        b = state["net.%d.bias" % idx].detach().cpu().numpy().astype(np.float32)
        conv.append({
            "out_channels": int(w.shape[0]),
            "in_channels": int(w.shape[1]),
            "kernel": int(w.shape[2]),
            "stride": 2,
            "padding": 4,
            "weight": b64_f32(w.reshape(-1)),
            "bias": b64_f32(b.reshape(-1)),
        })
    fc_w = state["fc.weight"].detach().cpu().numpy().astype(np.float32)
    fc_b = state["fc.bias"].detach().cpu().numpy().astype(np.float32)

    model_json = {
        "version": "puf_apc_v1",
        "created": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "input_points": args.points,
        "dim": args.dim,
        "threshold": theta,
        "ids": IDS,
        "anchors": ANCHORS,
        "conv": conv,
        "fc": {
            "out_features": int(fc_w.shape[0]),
            "in_features": int(fc_w.shape[1]),
            "weight": b64_f32(fc_w.reshape(-1)),
            "bias": b64_f32(fc_b.reshape(-1)),
        },
        "prototypes": [b64_f32(p) for p in prototypes],
        "threshold_source": "round3-4 OUT frame-median self-score p%d" % int(args.fnir * 100),
        "train_data": os.path.relpath(data, PROJECT).replace("\\", "/"),
        "weights": os.path.relpath(weights, PROJECT).replace("\\", "/"),
    }
    os.makedirs(os.path.dirname(os.path.abspath(args.model_out)), exist_ok=True)
    with open(args.model_out, "w", encoding="utf-8") as f:
        json.dump(model_json, f, ensure_ascii=False, indent=1)
    print("写出 %s（%.2f MB）" % (args.model_out, os.path.getsize(args.model_out) / 1048576.0))

    # 验证夹具：轮 3、IN1/OUT1、一帧 4 窗
    fixture = build_fixture(data, args.points, model, prototypes, theta, device)
    os.makedirs(os.path.dirname(os.path.abspath(args.fixture_out)), exist_ok=True)
    with open(args.fixture_out, "w", encoding="utf-8") as f:
        json.dump(fixture, f, ensure_ascii=False, indent=1)
    print("写出 %s（%.1f KB）" % (args.fixture_out, os.path.getsize(args.fixture_out) / 1024.0))
    print("夹具帧 %d 身份 %s 最大分数 %.4f" % (fixture["source"]["frame"],
                                               IDS[int(np.argmax(fixture["scores"]))],
                                               max(fixture["scores"])))
    return 0


def build_fixture(data, points, model, prototypes, theta, device):
    rows = []
    with open(os.path.join(data, "segments.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["valid"] != "1":
                continue
            if int(r["round"]) != 3 or int(r["in_ch"]) != 1 or int(r["out_ch"]) != 1:
                continue
            if r["seg_type"] != "OUT":
                continue
            rows.append(r)
    frames = sorted({int(r["frame"]) for r in rows})
    if not frames:
        raise SystemExit("夹具：轮 3 IN1/OUT1 没有有效 OUT 窗口")
    frame_no = frames[0]
    frame_rows = sorted((r for r in rows if int(r["frame"]) == frame_no),
                        key=lambda r: int(r["window"]))
    if len(frame_rows) != 4:
        raise SystemExit("夹具：帧 %d 有效窗口 %d，期望 4" % (frame_no, len(frame_rows)))
    rel = frame_rows[0]["vector_file"]
    arr = np.fromfile(os.path.join(data, rel), dtype="<f4").reshape(-1, points)
    windows = np.stack([arr[int(r["vector_index"])] for r in frame_rows]).astype(np.float32)

    with torch.no_grad():
        emb = model(torch.from_numpy(windows).to(device)).cpu().numpy()[0].astype(np.float32)
    scores = (prototypes @ emb).astype(float).tolist()

    return {
        "version": "puf_apc_v1",
        "source": {
            "data": os.path.relpath(data, PROJECT).replace("\\", "/"),
            "round": 3, "in_ch": 1, "out_ch": 1, "frame": frame_no,
            "window_indices": [int(r["vector_index"]) for r in frame_rows],
        },
        "threshold": theta,
        "ids": IDS,
        "window_points": points,
        "windows_base64": [b64_f32(w) for w in windows],
        "embedding_base64": b64_f32(emb),
        "scores": [round(float(s), 8) for s in scores],
    }


if __name__ == "__main__":
    sys.exit(main())
