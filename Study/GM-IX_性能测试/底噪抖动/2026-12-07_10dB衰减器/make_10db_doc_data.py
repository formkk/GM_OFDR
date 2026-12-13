import csv
import shutil
from pathlib import Path

import numpy as np

ROOT = Path(r"c:\Mycode\GM-OFDR\devices\yinxun2\capture\roi_il_retest_20261201_152449")
OUT = Path(r"c:\Mycode\GM-OFDR\Study\GM-IX_底噪抖动_2026-12-07\10db_4frames")
PITCH = 0.0004258363425773126
SEG = 1024
OFFSET = -90.0
FRAMES = [0, 1, 2, 3]
START, END = 5636, 6659  # 台阶前 2.400014~2.835644 m

OUT.mkdir(parents=True, exist_ok=True)
data = {i: np.fromfile(ROOT / ("state1_m1_%03d.bin" % i), dtype="<f8") for i in FRAMES}

for i in FRAMES:
    shutil.copy2(ROOT / ("state1_m1_%03d.bin" % i), OUT / ("state1_m1_%03d.bin" % i))

summary = []
rows = []
for i in FRAMES:
    seg = data[i][START:END + 1] - 90.0
    dev = np.abs(seg - seg.mean())
    summary.append({
        "frame": i,
        "mean_db": float(seg.mean()),
        "avg_jitter_db": float(dev.mean()),
        "p95_jitter_db": float(np.percentile(dev, 95)),
        "max_jitter_db": float(seg.max() - seg.min()),
    })
    for k, v in enumerate(seg):
        rows.append({"frame": i, "index": START + k,
                     "distance_m": (START + k) * PITCH,
                     "level_raw_db": float(v - OFFSET),
                     "level_display_db": float(v)})

with open(OUT / "segments.csv", "w", encoding="utf-8", newline="") as f:
    f.write("# 台阶前段逐点电平（1024 点/帧），level_raw_db=厂商原始 reflection_db，"
            "level_display_db=raw-90；pitch=%.12f\n" % PITCH)
    w = csv.DictWriter(f, fieldnames=list(rows[0].keys()))
    w.writeheader()
    w.writerows(rows)

with open(OUT / "summary_4frames.csv", "w", encoding="utf-8", newline="") as f:
    w = csv.DictWriter(f, fieldnames=list(summary[0].keys()))
    w.writeheader()
    w.writerows(summary)

readme = """GM-IX 10 dB 衰减器数据：台阶前段（4 帧）
数据目录：devices/yinxun2/capture/roi_il_retest_20261201_152449
文件：state1_m1_000.bin ~ state1_m1_003.bin
格式：little-endian float64，每帧 160000 点，无文件头
轴：distance[i] = i * 0.0004258363425773126 m
电平：文件内为原始 reflection_db；显示电平 = 原始 − 90 dB
分段：台阶前 2.400014 ~ 2.835644 m（idx 5636 ~ 6659），每帧 1024 点
指标（均基于显示电平）：
  均值 = 段内 1024 点均值
  平均抖动 = |L - 均值| 的平均
  95% 抖动幅度 = |L - 均值| 的 95% 分位
  帧内最大抖动幅度 = max - min
segments.csv：台阶前段逐点电平（原始/显示两列），4096 行
summary_4frames.csv：4 帧
"""
(OUT / "README.txt").write_text(readme, encoding="utf-8")

for r in summary:
    print(r)
