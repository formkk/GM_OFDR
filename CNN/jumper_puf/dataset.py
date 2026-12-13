# -*- coding: utf-8 -*-
"""索引 jumper_windows_20261118，按物理跳线分组，提供打分与分块工具。

类别口径：物理跳线。S2 用 in_ch，OUT 用 out_ch；窗口是同一身份的独立抽样。
"""

from __future__ import annotations

import csv
import os
from dataclasses import dataclass

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", ".."))
DATA = os.path.join(PROJECT, "devices", "yinxun2", "capture", "jumper_windows_20261118")
NPTS = 2048
SESSION_A = "20261117_1006"   # 注册
SESSION_B = "20261118_090917"  # 查询
SESSIONS = (SESSION_A, SESSION_B)


@dataclass
class Bundle:
    X: np.ndarray        # (N, 2048) float32，已去趋势并标准化
    seg: np.ndarray      # 'S2' / 'OUT'
    session: np.ndarray  # 0=注册会话，1=查询会话
    ident: np.ndarray    # 1..8
    window: np.ndarray
    round: np.ndarray
    frame: np.ndarray
    group: np.ndarray = None  # 同一 (会话, 轮, 路由, 窗) 的 8 帧共享一个组号

    def select(self, seg=None, session=None, ident=None):
        m = np.ones(len(self.X), dtype=bool)
        if seg is not None:
            m &= self.seg == seg
        if session is not None:
            m &= self.session == session
        if ident is not None:
            m &= self.ident == ident
        return np.flatnonzero(m)


def load(root=DATA):
    by_file = {}
    with open(os.path.join(root, "segments.csv"), newline="", encoding="utf-8") as f:
        for r in csv.DictReader(f):
            if r["valid"] != "1":
                continue
            by_file.setdefault(r["vector_file"], []).append(r)

    rows = []
    for rel, items in by_file.items():
        arr = np.fromfile(os.path.join(root, rel), dtype="<f4").reshape(-1, NPTS)
        for r in items:
            idx = int(r["vector_index"])
            if not np.all(np.isfinite(arr[idx])):
                continue
            rows.append((r["session"], int(r["round"]), int(r["in_ch"]), int(r["out_ch"]),
                         int(r["frame"]), r["seg_type"], int(r["window"]), arr[idx]))
    rows.sort(key=lambda t: (t[0], t[1], t[2], t[3], t[6], t[4]))

    session_names = sorted({t[0] for t in rows})
    session = np.array([session_names.index(t[0]) for t in rows], dtype=np.int64)
    seg = np.array([t[5] for t in rows])
    ident = np.array([t[2] if t[5] == "S2" else t[3] for t in rows], dtype=np.int64)

    group = np.zeros(len(rows), dtype=np.int64)
    prev, gid = None, -1
    for n, t in enumerate(rows):
        key = (t[0], t[1], t[2], t[3], t[6])
        if key != prev:
            gid += 1
            prev = key
        group[n] = gid

    return Bundle(
        X=np.stack([t[7] for t in rows]).astype(np.float32),
        seg=seg, session=session, ident=ident,
        window=np.array([t[6] for t in rows], dtype=np.int64),
        round=np.array([t[1] for t in rows], dtype=np.int64),
        frame=np.array([t[4] for t in rows], dtype=np.int64),
        group=group,
    )


def normalize(v):
    v = np.asarray(v, dtype=np.float64)
    v = v - v.mean()
    n = np.linalg.norm(v)
    return v / n if n > 0 else v


def chunk_prototypes(bundle, idx, k, trials, seed=0):
    """把 idx 打散后按 k 帧切块，返回至多 trials 个平均向量（已归一化）。"""
    rng = np.random.default_rng(seed)
    order = rng.permutation(len(idx))
    out = []
    for t in range(trials):
        part = order[t * k:(t + 1) * k]
        if len(part) < k:
            break
        out.append(normalize(bundle.X[idx[part]].astype(np.float64).mean(0)))
    return out


def chunk_embedding_prototypes(embed_fn, bundle, idx, k, trials, seed=0, batch=512):
    """同 chunk_prototypes，但先逐帧 embedding 再平均（与测试口径一致）。"""
    rng = np.random.default_rng(seed)
    order = rng.permutation(len(idx))
    out = []
    for t in range(trials):
        part = order[t * k:(t + 1) * k]
        if len(part) < k:
            break
        e = embed_fn(bundle.X[idx[part]])
        m = e.astype(np.float64).mean(0)
        out.append(m / (np.linalg.norm(m) + 1e-12))
    return out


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
    idx = int(np.argmin(np.abs(tpr - fpr)))
    return float(auc), float((tpr[idx] + fpr[idx]) / 2.0)
