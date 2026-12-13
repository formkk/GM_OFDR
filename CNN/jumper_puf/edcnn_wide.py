# -*- coding: utf-8 -*-
"""EDCNN-Wide：保留宽带细节的 EDCNN 变体。

与 `train_edcnn.EDCNN` 的差异只有两处，目标都是不让细结构被压掉：
  - stem 步长 4 → 2（少一次 2 倍下采样）；
  - 末端全局平均 → **8 段分段平均**（128 通道 × 8 段 = 1024 维），再线性投到 96 维。

动机见评估文档 §15.4：可迁移的身份信息是宽带相干（全带近似平坦），
全局平均会把局部相位压成常数，导致"训练集完美、跨轮为零"。
"""

from __future__ import annotations

import torch
import torch.nn as nn
import torch.nn.functional as F

from train_edcnn import MSBlock

SEGMENTS = 8
EMB = 96


class EDCNNWide(nn.Module):
    def __init__(self, emb=EMB, segments=SEGMENTS):
        super().__init__()
        self.segments = segments
        self.stem = nn.Sequential(
            nn.Conv1d(1, 16, 15, stride=2, padding=7, bias=False),
            nn.BatchNorm1d(16), nn.GELU())
        self.b1 = MSBlock(16, 32, (5, 9, 17), (1, 2, 4))
        self.b2 = MSBlock(32, 64, (5, 9, 17), (1, 2, 4))
        self.b3 = MSBlock(64, 96, (5, 9, 17), (2, 4, 8))
        self.b4 = MSBlock(96, 128, (5, 9, 17), (4, 8, 16))
        self.head = nn.Linear(128 * segments, emb)

    def forward(self, x):
        y = self.b4(self.b3(self.b2(self.b1(self.stem(x)))))
        z = F.adaptive_avg_pool1d(y, self.segments).flatten(1)
        return F.normalize(self.head(z), dim=1)


def receptive_field():
    r, j = 1, 1
    for k, s, d in ((15, 2, 1), (17, 2, 4), (17, 2, 4), (17, 2, 8), (17, 2, 16)):
        r += (k - 1) * d * j
        j *= s
    return r
