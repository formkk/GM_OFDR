"""相邻峰间光纤段的帧间稳定性评估（跳线身份识别影响分析）。

对每一路（IN×OUT）的 8 帧曲线：
- 在帧均值曲线上按产品口径找峰（中位电平 + 30 dB，合并间隔 50 行）；
- 取相邻峰之间的内部区间（两侧各留 0.05 m 保护带）作为「光纤段」；
- 逐段计算帧间一致性（线性去趋势后的余弦）、时间抖动 σ、空间纹波 σ、电平漂移；
- 对最后一段（远端跳线本体，即指纹取样段）另算产品口径指纹指标，并与固定锚点口径对照，
  以区分「锚点错位」与「信号本身不稳」。

用法：
    .\\.venv\\Scripts\\python.exe src\\ocs_segment_stability.py `
        --dir data\\rawdata\\capture_20261113_142707 --out ..\\..\\.tmp\\segstab
"""

from __future__ import annotations

import argparse
import csv
from itertools import combinations
from pathlib import Path

import numpy as np

PITCH = 185e-6              # 行→米（与 JumperFingerprint 一致）
GUARD_M = 0.05              # 峰两侧保护带
PEAK_MARGIN_DB = 30.0       # 相对中位电平的峰阈值
PEAK_MERGE_ROWS = 50

FP_LO_M, FP_HI_M = 10.40, 12.90
FP_BACK_M, FP_GUARD_M = 0.90, 0.08
FP_POINTS, FP_DETREND, FP_SHIFT = 2048, 4, 2


def load_route(route_dir: Path) -> np.ndarray:
    frames = []
    for path in sorted(route_dir.glob("frame_*.bin")):
        data = path.read_bytes()
        end = data.find(b"!")
        body = data[:end]
        if len(body) % 10:
            body = body[-(len(body) // 10) * 10:]
        frames.append(np.frombuffer(body, dtype="S10").astype(np.float64))
    if not frames:
        raise ValueError(f"{route_dir} 无帧")
    return np.stack(frames)


def find_peaks(levels: np.ndarray) -> list[tuple[int, int, int]]:
    """阈值分段找峰，返回 (start, end, top) 行号列表。"""
    thr = float(np.median(levels)) + PEAK_MARGIN_DB
    idx = np.flatnonzero(levels > thr)
    if idx.size == 0:
        return []
    groups = np.split(idx, np.flatnonzero(np.diff(idx) > 1) + 1)
    merged: list[np.ndarray] = []
    for g in groups:
        if merged and g[0] - merged[-1][-1] - 1 <= PEAK_MERGE_ROWS:
            merged[-1] = np.concatenate([merged[-1], g])
        else:
            merged.append(g)
    return [(int(g[0]), int(g[-1]), int(g[np.argmax(levels[g])])) for g in merged]


def detrend(rows: np.ndarray) -> np.ndarray:
    """逐行减去线性趋势与均值；rows 形状 (帧数, 长度)。"""
    n = rows.shape[1]
    if n < 4:
        return rows - rows.mean(axis=1, keepdims=True)
    t = np.linspace(-0.5, 0.5, n)
    slope = rows.dot(t) / t.dot(t)
    return rows - rows.mean(axis=1, keepdims=True) - slope[:, None] * t


def cosine(a: np.ndarray, b: np.ndarray) -> float:
    a = a - a.mean()
    b = b - b.mean()
    d = np.linalg.norm(a) * np.linalg.norm(b)
    return float(a.dot(b) / d) if d > 0 else float("nan")


def pair_cosines(rows: np.ndarray) -> np.ndarray:
    return np.array([cosine(rows[i], rows[j])
                     for i, j in combinations(range(rows.shape[0]), 2)])


def band(rows: np.ndarray, a: int, b: int) -> np.ndarray:
    return rows[:, a:b]


def segment_metrics(rows: np.ndarray, tail_std_db: float = float("nan")) -> dict:
    """rows: (8, L) 原始 dB 值（已截取段内）。tail_std_db 为无信号尾段的时间抖动控制。"""
    flat = detrend(rows)
    pair = pair_cosines(flat)
    half = rows.shape[0] // 2
    half_cos = cosine(flat[:half].mean(axis=0), flat[half:].mean(axis=0))
    level = rows.mean(axis=1)
    rms_pair = float(np.mean([np.sqrt(np.mean((rows[i] - rows[j]) ** 2))
                              for i, j in combinations(range(rows.shape[0]), 2)]))
    tw = float(np.mean(rows.std(axis=0)))
    return {
        "span_m": rows.shape[1] * PITCH,
        "level_db": float(np.median(level)),
        "level_std_db": float(level.std()),
        "level_drift_db": float(level.max() - level.min()),
        "bad_frames": int(np.sum(np.abs(level - np.median(level)) > 1.0)),
        "tw_std_db": tw,
        "tw_rel_db": tw - tail_std_db if np.isfinite(tail_std_db) else float("nan"),
        "rms_pair_db": rms_pair,
        "ripple_db": float(np.mean(flat.std(axis=1))),
        "min_pair_cos": float(np.min(pair)),
        "median_pair_cos": float(np.median(pair)),
        "half_cos": float(half_cos),
    }


def fp_extract(levels: np.ndarray, anchor: int) -> np.ndarray | None:
    back = int(round(FP_BACK_M / PITCH))
    guard = int(round(FP_GUARD_M / PITCH))
    start, end = anchor - back, anchor - guard
    if start < 0 or end > levels.size or end - start < 8:
        return None
    raw = np.interp(np.linspace(0, end - start - 1, FP_POINTS),
                    np.arange(end - start), levels[start:end])
    w = min(FP_DETREND, FP_POINTS // 4)
    if w >= 2:
        pad = np.pad(raw, (w // 2, w - 1 - w // 2), mode="edge")
        raw = raw - np.convolve(pad, np.ones(w) / w, mode="valid")
    sd = raw.std()
    return None if sd <= 1e-9 else (raw - raw.mean()) / sd


def shifted_cosine(a: np.ndarray, b: np.ndarray, max_shift: int) -> float:
    best = -np.inf
    n = a.size
    for shift in range(-max_shift, max_shift + 1):
        if shift > 0:
            x, y = a[shift:], b[:n - shift]
        elif shift < 0:
            x, y = a[:n + shift], b[-shift:]
        else:
            x, y = a, b
        if x.size < 8:
            continue
        x = x - x.mean()
        y = y - y.mean()
        den = np.linalg.norm(x) * np.linalg.norm(y)
        if den > 0:
            best = max(best, float(x.dot(y) / den))
    return best


def fp_metrics(vectors: list[np.ndarray]) -> dict:
    pair = np.array([shifted_cosine(vectors[i], vectors[j], FP_SHIFT)
                     for i, j in combinations(range(len(vectors)), 2)])
    half = len(vectors) // 2
    a = np.mean(vectors[:half], axis=0)
    b = np.mean(vectors[half:], axis=0)
    a = (a - a.mean()) / a.std()
    b = (b - b.mean()) / b.std()
    worst_i = int(np.argmin([shifted_cosine(v, np.mean(vectors, axis=0), FP_SHIFT)
                             for v in vectors]))
    kept = [v for i, v in enumerate(vectors) if i != worst_i]
    kept_pair = np.array([shifted_cosine(kept[i], kept[j], FP_SHIFT)
                          for i, j in combinations(range(len(kept)), 2)])
    return {
        "repeat": shifted_cosine(a, b, FP_SHIFT),
        "worst_pair": float(pair.min()),
        "median_pair": float(np.median(pair)),
        "trimmed_worst": float(kept_pair.min()),
        "drop_frame": worst_i,
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--out", default=None)
    ap.add_argument("--max-routes", type=int, default=0)
    args = ap.parse_args()

    root = Path(args.dir)
    out_dir = Path(args.out) if args.out else None
    if out_dir:
        out_dir.mkdir(parents=True, exist_ok=True)

    route_dirs = sorted(p for p in root.iterdir() if p.is_dir())
    if args.max_routes:
        route_dirs = route_dirs[:args.max_routes]

    route_rows: list[dict] = []
    seg_rows: list[dict] = []
    last_seg_curves: dict[tuple[int, int], np.ndarray] = {}

    for route_dir in route_dirs:
        name = route_dir.name
        try:
            in_ch = int(name.split("_")[0][2:])
            out_ch = int(name.split("_")[1][3:])
        except (IndexError, ValueError):
            continue
        frames = load_route(route_dir)
        n = frames.shape[0]
        mean_curve = frames.mean(axis=0)
        peaks = find_peaks(mean_curve)

        lo = int(round(FP_LO_M / PITCH))
        hi = int(round(FP_HI_M / PITCH))
        mean_anchor = lo + int(np.argmax(mean_curve[lo:hi]))

        # 无信号尾段（>13.6 m）逐点时间抖动，作各段 tw 的控制基线
        tail = frames[:, int(round(13.6 / PITCH)):]
        tail_tw = float(np.mean(tail.std(axis=0)))

        vectors, fixed_vectors, anchors, proms = [], [], [], []
        for row in frames:
            anchor = lo + int(np.argmax(row[lo:hi]))
            anchors.append(anchor)
            vec = fp_extract(row, anchor)
            if vec is not None:
                vectors.append(vec)
            fvec = fp_extract(row, mean_anchor)
            if fvec is not None:
                fixed_vectors.append(fvec)
            back = int(round(FP_BACK_M / PITCH))
            guard = int(round(FP_GUARD_M / PITCH))
            body = row[anchor - back:anchor - guard]
            proms.append(float(row[anchor] - np.median(body)))

        fp = fp_metrics(vectors) if len(vectors) >= 2 else {}
        fp_fixed = fp_metrics(fixed_vectors) if len(fixed_vectors) >= 2 else {}

        guard_rows = int(round(GUARD_M / PITCH))
        anchor_seg = None
        last_index = len(peaks) - 2
        zone = {}
        rest = {}
        if peaks:
            back = int(round(FP_BACK_M / PITCH))
            guard = int(round(FP_GUARD_M / PITCH))
            za, zb = mean_anchor - back, mean_anchor - guard
            if za >= 0 and zb <= frames.shape[1] and zb - za > 40:
                zone = segment_metrics(band(frames, za, zb), tail_tw)
            a0 = peaks[last_index][1] + guard_rows
            if za - a0 > 40:
                rest = segment_metrics(band(frames, a0, za), tail_tw)
        for k in range(len(peaks) - 1):
            a = peaks[k][1] + guard_rows
            b = peaks[k + 1][0] - guard_rows
            if b - a < 40:
                continue
            m = segment_metrics(band(frames, a, b), tail_tw)
            m.update({"in": in_ch, "out": out_ch, "seg": k + 1,
                      "from_m": a * PITCH, "to_m": b * PITCH,
                      "from_peak_m": peaks[k][2] * PITCH,
                      "to_peak_m": peaks[k + 1][2] * PITCH,
                      "from_last": last_index - k,
                      "has_anchor": int(k == last_index)})
            seg_rows.append(m)
            if k == last_index:
                anchor_seg = m
                last_seg_curves[(in_ch, out_ch)] = frames[:, a:b].mean(axis=0)

        route_rows.append({
            "in": in_ch, "out": out_ch,
            "n_peaks": len(peaks),
            "last_peak_m": peaks[-1][2] * PITCH if peaks else float("nan"),
            "anchor_m": mean_anchor * PITCH,
            "anchor_spread_mm": (max(anchors) - min(anchors)) * PITCH * 1000,
            "prominence_db": float(np.median(proms)),
            "prominence_min_db": float(np.min(proms)),
            "frames_low_prom": int(np.sum(np.array(proms) < 25.0)),
            "median_db": float(np.median(mean_curve)),
            "tail_tw_db": tail_tw,
            "frames": len(vectors),
            **{f"fp_{k}": v for k, v in fp.items()},
            **{f"fixed_{k}": v for k, v in fp_fixed.items()},
            "seg_last_min_pair": (anchor_seg or {}).get("min_pair_cos", float("nan")),
            "seg_last_half_cos": (anchor_seg or {}).get("half_cos", float("nan")),
            "seg_last_tw_std": (anchor_seg or {}).get("tw_std_db", float("nan")),
            "seg_last_tw_rel": (anchor_seg or {}).get("tw_rel_db", float("nan")),
            "seg_last_ripple": (anchor_seg or {}).get("ripple_db", float("nan")),
            "seg_last_level": (anchor_seg or {}).get("level_db", float("nan")),
            "seg_last_bad": (anchor_seg or {}).get("bad_frames", -1),
            "zone_half_cos": zone.get("half_cos", float("nan")),
            "zone_min_pair": zone.get("min_pair_cos", float("nan")),
            "zone_tw_std": zone.get("tw_std_db", float("nan")),
            "rest_half_cos": rest.get("half_cos", float("nan")),
            "rest_min_pair": rest.get("min_pair_cos", float("nan")),
            "rest_span_m": rest.get("span_m", 0.0),
        })

    # ---- 汇总输出 ----
    def dump(name: str, rows: list[dict]) -> None:
        if not out_dir or not rows:
            return
        with (out_dir / name).open("w", newline="", encoding="utf-8") as fh:
            wr = csv.DictWriter(fh, fieldnames=list(rows[0].keys()))
            wr.writeheader()
            wr.writerows(rows)

    dump("routes.csv", route_rows)
    dump("segments.csv", seg_rows)

    print(f"路线 {len(route_rows)} 条，段 {len(seg_rows)} 个")
    counts = {}
    for r in route_rows:
        counts[r["n_peaks"]] = counts.get(r["n_peaks"], 0) + 1
    print("峰数分布", counts)

    print("\n== 按「距末端第 k 段」聚合（L1=远端跳线本体，L2=其前一邻段） ==")
    print(f"{'段':>4} {'段数':>4} {'跨度中位m':>9} {'电平中位dB':>10} "
          f"{'minPair 中位/最低':>18} {'halfCos 中位':>12} {'twσ中位dB':>9} "
          f"{'twσ-尾段':>8} {'纹波σ中位':>9}")
    for k in range(0, 8):
        rows = [s for s in seg_rows if s["from_last"] == k]
        if not rows:
            continue
        label = "L1" if k == 0 else f"L{k + 1}"
        print(f"{label:>4} {len(rows):>6} {np.median([s['span_m'] for s in rows]):>9.3f} "
              f"{np.median([s['level_db'] for s in rows]):>10.1f} "
              f"{np.median([s['min_pair_cos'] for s in rows]):>8.3f}/"
              f"{min(s['min_pair_cos'] for s in rows):>7.3f} "
              f"{np.median([s['half_cos'] for s in rows]):>12.3f} "
              f"{np.median([s['tw_std_db'] for s in rows]):>9.2f} "
              f"{np.median([s['tw_rel_db'] for s in rows]):>8.2f} "
              f"{np.median([s['ripple_db'] for s in rows]):>9.2f}")

    tail = np.array([r["tail_tw_db"] for r in route_rows])
    print(f"\n无信号尾段（>13.6 m）逐点时间抖动：中位 {np.median(tail):.2f} dB，"
          f"p10~p90 {np.percentile(tail, 10):.2f}~{np.percentile(tail, 90):.2f} dB")
    l1 = [s for s in seg_rows if s["from_last"] == 0]
    gaps = [s["span_m"] + 2 * GUARD_M for s in l1]
    print(f"L1 峰-峰间距 {min(gaps):.3f}~{max(gaps):.3f} m；指纹窗占 0.90 m + 0.08 m 保护带，"
          f"最窄一处余量 {min(gaps) - 0.98:.3f} m")
    healthy = [r["fp_trimmed_worst"] for r in route_rows
               if r.get("fp_trimmed_worst", 0) >= 0.08]
    print(f"健康路线（trimmed ≥0.08，{len(healthy)} 条）trimmed worst："
          f"min {min(healthy):+.3f} 中位 {np.median(healthy):+.3f}")

    print("\n== 指纹口径分位 ==")
    for key in ("fp_repeat", "fp_worst_pair", "fp_trimmed_worst",
                "seg_last_min_pair", "seg_last_half_cos", "seg_last_tw_rel"):
        vals = np.array([r.get(key, np.nan) for r in route_rows], float)
        vals = vals[np.isfinite(vals)]
        print(f"{key:>20}: min {vals.min():+.3f}  p10 {np.percentile(vals, 10):+.3f}  "
              f"中位 {np.median(vals):+.3f}  p90 {np.percentile(vals, 90):+.3f}  max {vals.max():+.3f}")
    gate = [r for r in route_rows if r.get("fp_trimmed_worst", 1) < 0.08]
    print(f"trimmed worst < 0.08（采集质量门槛）的路线：{len(gate)}/64")
    for r in gate:
        print(f"  IN{r['in']}→OUT{r['out']}  trimmed {r['fp_trimmed_worst']:+.3f}  "
              f"worst {r['fp_worst_pair']:+.3f}  L1 minPair {r['seg_last_min_pair']:+.3f}")

    print("\n== 段级异常：minPair < 0.05 的段（全部 448 段） ==")
    bad = [s for s in seg_rows if s["min_pair_cos"] < 0.05]
    print(f"共 {len(bad)} 段；其中 L1 {sum(1 for s in bad if s['from_last'] == 0)} 段")
    for s in sorted(bad, key=lambda x: x["min_pair_cos"])[:20]:
        print(f"  IN{s['in']}→OUT{s['out']} L{s['from_last'] + 1} "
              f"{s['from_m']:.2f}~{s['to_m']:.2f}m minPair {s['min_pair_cos']:+.3f} "
              f"half {s['half_cos']:+.3f} twσ {s['tw_std_db']:.2f}(rel {s['tw_rel_db']:+.2f}) "
              f"坏帧 {s['bad_frames']}")

    print("\n== 远端段 L1 帧间一致性最差的 15 条路线 ==")
    worst = sorted(route_rows, key=lambda r: r.get("seg_last_min_pair", 9))[:15]
    print(f"{'IN':>2} {'OUT':>3} {'锚点m':>7} {'锚距mm':>6} {'显著度dB':>8} "
          f"{'L1 minPair':>10} {'L1 half':>7} {'L1 twσ':>7} {'坏帧':>4} "
          f"{'指纹 worst':>9} {'指纹 repeat':>9}")
    for r in worst:
        print(f"{r['in']:>2} {r['out']:>3} {r['anchor_m']:>7.3f} {r['anchor_spread_mm']:>6.2f} "
              f"{r['prominence_db']:>8.1f} {r['seg_last_min_pair']:>10.3f} "
              f"{r['seg_last_half_cos']:>7.3f} {r['seg_last_tw_std']:>7.2f} "
              f"{r['seg_last_bad']:>4} "
              f"{r.get('fp_worst_pair', float('nan')):>9.3f} {r.get('fp_repeat', float('nan')):>9.3f}")

    print("\n== 指纹口径：动态锚点 vs 固定锚点 ==")
    dyn_w = [r.get("fp_worst_pair") for r in route_rows if "fp_worst_pair" in r]
    fix_w = [r.get("fixed_worst_pair") for r in route_rows if "fixed_worst_pair" in r]
    dyn_m = [r.get("fp_median_pair") for r in route_rows if "fp_median_pair" in r]
    fix_m = [r.get("fixed_median_pair") for r in route_rows if "fixed_median_pair" in r]
    print(f"worst pair 中位：动态 {np.median(dyn_w):.3f}  固定 {np.median(fix_w):.3f}")
    print(f"median pair 中位：动态 {np.median(dyn_m):.3f}  固定 {np.median(fix_m):.3f}")

    # ---- 相关性 ----
    def corr(xs, ys):
        xs, ys = np.asarray(xs, float), np.asarray(ys, float)
        ok = np.isfinite(xs) & np.isfinite(ys)
        return float(np.corrcoef(xs[ok], ys[ok])[0, 1]) if ok.sum() > 2 else float("nan")

    print("\n== 相关（64 条路线） ==")
    print(f"L1 半段余弦 vs 指纹 repeat        {corr([r.get('seg_last_half_cos') for r in route_rows], [r.get('fp_repeat') for r in route_rows]):+.3f}")
    print(f"L1 最差帧对 vs 指纹 worst pair    {corr([r.get('seg_last_min_pair') for r in route_rows], [r.get('fp_worst_pair') for r in route_rows]):+.3f}")
    print(f"L1 twσ(dB) vs 指纹 worst pair     {corr([r.get('seg_last_tw_std') for r in route_rows], [r.get('fp_worst_pair') for r in route_rows]):+.3f}")
    print(f"锚点帧间极差 vs 指纹 worst pair   {corr([r['anchor_spread_mm'] for r in route_rows], [r.get('fp_worst_pair') for r in route_rows]):+.3f}")
    print(f"锚点帧间极差 vs 固定锚 worst pair {corr([r['anchor_spread_mm'] for r in route_rows], [r.get('fixed_worst_pair') for r in route_rows]):+.3f}")
    print(f"L1 minPair vs 固定锚 worst pair   {corr([r.get('seg_last_min_pair') for r in route_rows], [r.get('fixed_worst_pair') for r in route_rows]):+.3f}")
    print(f"L1 halfCos vs 固定锚 worst pair   {corr([r.get('seg_last_half_cos') for r in route_rows], [r.get('fixed_worst_pair') for r in route_rows]):+.3f}")
    print(f"锚点显著度 vs 指纹 worst pair     {corr([r['prominence_db'] for r in route_rows], [r.get('fp_worst_pair') for r in route_rows]):+.3f}")

    print("\n== 按输入 / 输出聚合（L1 帧间一致性中位 / 指纹 trimmed 中位） ==")
    for key, label in (("in", "IN"), ("out", "OUT")):
        print(f"-- {label} --")
        for ch in range(1, 9):
            rs = [r for r in route_rows if r[key] == ch]
            print(f"  {label}{ch}: L1 minPair {np.median([r['seg_last_min_pair'] for r in rs]):+.3f}  "
                  f"halfCos {np.median([r['seg_last_half_cos'] for r in rs]):+.3f}  "
                  f"fp repeat {np.median([r['fp_repeat'] for r in rs]):+.3f}  "
                  f"fp trimmed {np.median([r['fp_trimmed_worst'] for r in rs]):+.3f}  "
                  f"不合格 {sum(1 for r in rs if r['fp_trimmed_worst'] < 0.08)}/8")

    print("\n== 帧级退化（锚点显著度 <25 dB，即产品「光路未切通」判据） ==")
    low = [r for r in route_rows if r["frames_low_prom"] > 0]
    print(f"涉及路线 {len(low)}/64，低显著度帧合计 {sum(r['frames_low_prom'] for r in low)} 帧")
    for r in sorted(low, key=lambda x: -x["frames_low_prom"]):
        print(f"  IN{r['in']}→OUT{r['out']} 低显著度 {r['frames_low_prom']}/8 帧，"
              f"最低 {r['prominence_min_db']:.1f} dB（中位 {r['prominence_db']:.1f}），"
              f"fp repeat {r['fp_repeat']:+.3f} trimmed {r['fp_trimmed_worst']:+.3f}")

    print("\n== 指纹取样窗 vs 跳线本体其余部分（按 OUT 取中位） ==")
    print(f"{'OUT':>3} {'窗 halfCos':>10} {'窗 minPair':>10} {'其余 halfCos':>12} "
          f"{'其余 minPair':>12} {'其余段长m':>9}")
    for out_ch in range(1, 9):
        rs = [r for r in route_rows if r["out"] == out_ch]
        print(f"{out_ch:>3} {np.median([r['zone_half_cos'] for r in rs]):>10.3f} "
              f"{np.median([r['zone_min_pair'] for r in rs]):>10.3f} "
              f"{np.median([r['rest_half_cos'] for r in rs]):>12.3f} "
              f"{np.median([r['rest_min_pair'] for r in rs]):>12.3f} "
              f"{np.median([r['rest_span_m'] for r in rs]):>9.3f}")

    print("\n== 同 OUT 跨输入：L1 段均值曲线一致性（8 输入两两余弦） ==")
    print(f"{'OUT':>3} {'最低':>6} {'中位':>6} {'最高':>6}  {'帧内 halfCos 中位':>16}")
    for out_ch in range(1, 9):
        curves = [last_seg_curves[(i, out_ch)] for i in range(1, 9)
                  if (i, out_ch) in last_seg_curves]
        if len(curves) < 2:
            continue
        n = min(c.size for c in curves)
        cs = [cosine(curves[i][:n], curves[j][:n]) for i, j in combinations(range(len(curves)), 2)]
        hal = [r["seg_last_half_cos"] for r in route_rows if r["out"] == out_ch]
        print(f"{out_ch:>3} {min(cs):>6.3f} {np.median(cs):>6.3f} {max(cs):>6.3f}  {np.median(hal):>16.3f}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
