"""帧数扫描：标定/检查各需要多少帧。

用 run_in1（固定输入 1、逐 OUT 口各 16 帧）复现上位机的特征提取链路：
每帧在锚定区间找最强峰 → 取 [远���-0.90, 远端-0.08) m → 重采样 2048 → 去均值单位方差。
分别评估：
  A 标定 8 帧、检查 m 帧（检查能否少帧）
  B 标定 m 帧、检查 8 帧（标定能否少帧）
  C 分半重复性随累计帧数（阈值推导依据）
"""

import sys
from itertools import combinations
from pathlib import Path

import numpy as np

sys.path.insert(0, r"c:\Mycode\GM-OFDR\CNN\src")
from lga50_io import parse_raw_frames

STEP = 185.0e-6
BACK = 0.90
GUARD = 0.08
POINTS = 2048
ROOT = Path(r"c:\Mycode\GM-OFDR\CNN\data\ocs8x8\run_in1")
CAL_FRAMES = 8


def extract(levels):
    lo, hi = int(10.40 / STEP), int(12.90 / STEP)
    anchor = lo + int(np.argmax(levels[lo:hi]))
    a0, a1 = anchor - int(BACK / STEP), anchor - int(GUARD / STEP)
    if a0 < 0 or a1 > levels.size or a1 - a0 < 8:
        return None
    seg = levels[a0:a1]
    x = np.linspace(0.0, seg.size - 1.0, POINTS)
    v = np.interp(x, np.arange(seg.size), seg)
    v = v - v.mean()
    n = np.linalg.norm(v)
    return None if n == 0 else (v / n).astype(np.float32)


def load():
    data = {}
    for j in range(1, 9):
        files = sorted((ROOT / f"route_{j:02d}").glob("frame_*.bin"))
        frames = np.concatenate([parse_raw_frames(f) for f in files])
        vecs = [v for v in (extract(fr) for fr in frames) if v is not None]
        data[j] = np.stack(vecs)
    return data


def avg(vecs):
    m = vecs.mean(axis=0)
    n = np.linalg.norm(m)
    return m / n if n > 0 else m


def sims(templates, probe):
    return np.array([float(probe.dot(templates[j - 1])) for j in range(1, 9)])


def scan(data, cal_n, chk_n, label):
    temps = {j: avg(data[j][:cal_n]) for j in range(1, 9)}
    temps = np.stack([temps[j] for j in range(1, 9)])
    same, diff, hits = [], [], 0
    total = 0
    for j in range(1, 9):
        probe = avg(data[j][CAL_FRAMES:CAL_FRAMES + chk_n])
        s = sims(temps, probe)
        own = j - 1
        same.append(s[own])
        diff.extend(np.delete(s, own).tolist())
        hits += int(np.argmax(s) == own)
        total += 1
    same, diff = np.array(same), np.array(diff)
    genu = same.min()
    impo = diff.max()
    thr = max(0.10, genu - 0.10)
    margin = max(0.05, (genu - impo) / 2.0)
    uncertain = int((same < thr).sum())
    print(f"{label}  同源 p5 {np.percentile(same, 5):+.3f} 中位 {np.median(same):+.3f} 最小 {genu:+.3f}"
          f" | 异源 中位 {np.median(diff):+.3f} 最大 {impo:+.3f}"
          f" | rank1 {hits}/{total} | 推导阈值 {thr:.2f}/{margin:.2f} | 同源低于阈值 {uncertain}/{total}")


def main():
    data = load()
    print(f"每口有效帧 {min(len(v) for v in data.values())}")
    print("\n== A 标定 8 帧，检查 m 帧 ==")
    for m in (1, 2, 4, 6, 8):
        scan(data, CAL_FRAMES, m, f"检查 {m} 帧")
    print("\n== B 标定 m 帧，检查 8 帧 ==")
    for m in (1, 2, 4, 6, 8):
        scan(data, m, CAL_FRAMES, f"标定 {m} 帧")
    print("\n== C 分半重复性（m 帧内前后各半）==")
    for m in (2, 4, 6, 8, 12, 16):
        h = m // 2
        vals = [float(avg(data[j][:h]).dot(avg(data[j][h:2 * h]))) for j in range(1, 9)]
        print(f"{m:2d} 帧（{h}+{h}） 最小 {min(vals):+.3f} 中位 {np.median(vals):+.3f}  {np.round(vals, 3)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
