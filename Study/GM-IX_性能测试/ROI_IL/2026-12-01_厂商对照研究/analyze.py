#!/usr/bin/env python3
"""ROI IL 研究：m=1 vs m=4 的厂商汇总 IL、局部段差与曲线对比。

输入：
  data/roi_il_compare_*.csv           主实验（20 帧 m=1 / 20 帧 m=4，缺省 ROI）
  data/sweep/roi_il_compare_*.csv     ROI 扫描（6 组 ROI × m=1/4 × 5 帧）
  raw/m1n4/、raw/m4n4/                代表帧电平（float64，仅电平，轴按 pitch 重建）

输出：
  stats.md                            统计表
  vendor_il_frames.svg                逐帧厂商 IL
  curve_overlay_roi.svg               ROI 内平均曲线（m=1 / m=4）
  curve_overlay_full.svg              全轴平均曲线
  sweep_vendor_il.svg                 ROI 扫描：厂商 IL vs ROI
  local_vs_vendor.svg                 厂商 IL 与局部段差散点

只依赖标准库。用法（仓库根目录）：
  python Study/ROI-IL_reserch/analyze.py
"""
from __future__ import annotations

import math
import re
import statistics
from array import array
from pathlib import Path

HERE = Path(__file__).resolve().parent
DATA = HERE / "data"
RAW_M1 = HERE / "raw" / "m1n4"
RAW_M4 = HERE / "raw" / "m4n4"

PITCH_M1 = 0.0004258363425773126
PITCH_M4 = 0.0017033453703092503

COLOR_M1 = "#1f6feb"
COLOR_M4 = "#d97706"
COLOR_TEXT = "#2b3038"
COLOR_GRID = "#e3e6ea"
COLOR_AXIS = "#8a919b"


def read_frames(path: Path):
    """读逐帧汇总 CSV，返回 (meta, rows)。"""
    lines = path.read_text(encoding="utf-8").splitlines()
    header = lines[0]
    meta = {}
    m = re.search(r"m=(\d+)", header)
    n = re.search(r"n=(\d+)", header)
    roi = re.search(r"roi_native=\[([\d.]+),([\d.]+)\]", header)
    if m:
        meta["m"] = int(m.group(1))
    if n:
        meta["n"] = int(n.group(1))
    if roi:
        meta["roi"] = (float(roi.group(1)), float(roi.group(2)))

    cols = lines[1].split(",")
    rows = []
    for line in lines[2:]:
        if not line.strip():
            continue
        parts = line.split(",")
        row = {}
        for key, value in zip(cols, parts):
            try:
                row[key] = float(value)
            except ValueError:
                row[key] = value
        rows.append(row)
    return meta, rows


def finite(values):
    return [v for v in values if isinstance(v, float) and not math.isnan(v)]


def mean(values):
    vals = finite(values)
    return sum(vals) / len(vals) if vals else float("nan")


def sd(values):
    vals = finite(values)
    return statistics.stdev(vals) if len(vals) > 1 else float("nan")


def p2p(values):
    vals = finite(values)
    return max(vals) - min(vals) if vals else float("nan")


def corr(xs, ys):
    pairs = [(x, y) for x, y in zip(xs, ys)
             if isinstance(x, float) and isinstance(y, float)
             and not math.isnan(x) and not math.isnan(y)]
    if len(pairs) < 3:
        return float("nan")
    mx = sum(p[0] for p in pairs) / len(pairs)
    my = sum(p[1] for p in pairs) / len(pairs)
    sx = math.sqrt(sum((p[0] - mx) ** 2 for p in pairs))
    sy = math.sqrt(sum((p[1] - my) ** 2 for p in pairs))
    if sx == 0 or sy == 0:
        return float("nan")
    return sum((p[0] - mx) * (p[1] - my) for p in pairs) / (sx * sy)


def load_average(bin_dir: Path, pitch: float):
    """按帧求平均，返回 (axis, levels, frame_count)。"""
    files = sorted(bin_dir.glob("frame_*.bin"))
    if not files:
        raise SystemExit("缺少原始帧：%s" % bin_dir)
    total = None
    for path in files:
        data = array("d")
        data.frombytes(path.read_bytes())
        if total is None:
            total = array("d", data)
        else:
            for i in range(len(total)):
                total[i] += data[i]
    count = len(files)
    levels = [v / count for v in total]
    axis = [i * pitch for i in range(len(levels))]
    return axis, levels, count


def downsample(axis, levels, blocks=1200):
    """按块取 min/max，保留窄峰；返回 [(x, lo, hi)]。"""
    n = len(levels)
    if n <= blocks:
        return [(axis[i], levels[i], levels[i]) for i in range(n)]
    out = []
    for b in range(blocks):
        lo_i = n * b // blocks
        hi_i = max(lo_i + 1, n * (b + 1) // blocks)
        chunk = levels[lo_i:hi_i]
        out.append((axis[lo_i], min(chunk), max(chunk)))
    return out


def esc(text: str) -> str:
    return (text.replace("&", "&amp;").replace("<", "&lt;")
            .replace(">", "&gt;").replace('"', "&quot;"))


def plot_svg(path: Path, title: str, xlabel: str, ylabel: str, series,
             width=980, height=440, xlim=None, ylim=None, vlines=(), x_ticks=None):
    """series: [(label, color, [(x, y), ...], dashed)]"""
    left, right, top, bottom = 82, 26, 46, 62
    plot_w = width - left - right
    plot_h = height - top - bottom

    all_x = [p[0] for _, _, pts, _ in series for p in pts
             if math.isfinite(p[0]) and math.isfinite(p[1])]
    all_y = [p[1] for _, _, pts, _ in series for p in pts
             if math.isfinite(p[0]) and math.isfinite(p[1])]
    if not all_x:
        return
    x0 = min(all_x) if xlim is None else xlim[0]
    x1 = max(all_x) if xlim is None else xlim[1]
    y0 = min(all_y) if ylim is None else ylim[0]
    y1 = max(all_y) if ylim is None else ylim[1]
    if y1 - y0 < 1e-9:
        y0 -= 1
        y1 += 1
    pad_y = (y1 - y0) * 0.08
    y0 -= pad_y
    y1 += pad_y

    def px(x):
        return left + (x - x0) / (x1 - x0) * plot_w

    def py(y):
        return top + (y1 - y) / (y1 - y0) * plot_h

    parts = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        '<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d">' %
        (width, height, width, height),
        '<rect width="100%" height="100%" fill="#ffffff"/>',
        '<text x="%d" y="24" font-family="Segoe UI, Microsoft YaHei, sans-serif" '
        'font-size="15" font-weight="600" fill="%s">%s</text>' % (left, COLOR_TEXT, esc(title)),
    ]

    for k in range(5):
        y = y1 - (y1 - y0) * k / 4
        yp = py(y)
        parts.append('<line x1="%d" y1="%.1f" x2="%d" y2="%.1f" stroke="%s" stroke-width="1"/>' %
                     (left, yp, left + plot_w, yp, COLOR_GRID))
        parts.append('<text x="%d" y="%.1f" font-family="Consolas, monospace" font-size="11" '
                     'fill="%s" text-anchor="end">%s</text>' %
                     (left - 8, yp + 4, COLOR_AXIS, fmt(y)))
    if x_ticks:
        for i, label in enumerate(x_ticks):
            xp = px(i)
            parts.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="%s" stroke-width="1"/>' %
                         (xp, top, xp, top + plot_h, COLOR_GRID))
            parts.append('<text x="%.1f" y="%d" font-family="Consolas, monospace" font-size="9" '
                         'fill="%s" text-anchor="middle">%s</text>' %
                         (xp, top + plot_h + 18, COLOR_AXIS, esc(label)))
    else:
        for k in range(5):
            x = x0 + (x1 - x0) * k / 4
            xp = px(x)
            parts.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="%s" stroke-width="1"/>' %
                         (xp, top, xp, top + plot_h, COLOR_GRID))
            parts.append('<text x="%.1f" y="%d" font-family="Consolas, monospace" font-size="11" '
                         'fill="%s" text-anchor="middle">%s</text>' %
                         (xp, top + plot_h + 18, COLOR_AXIS, fmt(x)))

    for x in vlines:
        xp = px(x)
        parts.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="#b9c0c8" '
                     'stroke-dasharray="4 4" stroke-width="1"/>' % (xp, top, xp, top + plot_h))

    parts.append('<rect x="%d" y="%d" width="%d" height="%d" fill="none" stroke="%s"/>' %
                 (left, top, plot_w, plot_h, COLOR_AXIS))

    for label, color, pts, dashed in series:
        dash = ' stroke-dasharray="5 4"' if dashed else ""
        seg = []
        for x, y in pts:
            if not (math.isfinite(x) and math.isfinite(y)):
                if len(seg) > 1:
                    d = " ".join("%.2f,%.2f" % (px(a), py(b)) for a, b in seg)
                    parts.append('<polyline fill="none" stroke="%s" stroke-width="1.6"%s points="%s"/>' %
                                 (color, dash, d))
                seg = []
                continue
            seg.append((x, y))
        if len(seg) > 1:
            d = " ".join("%.2f,%.2f" % (px(a), py(b)) for a, b in seg)
            parts.append('<polyline fill="none" stroke="%s" stroke-width="1.6"%s points="%s"/>' %
                         (color, dash, d))

    # 图例
    lx = left + 12
    for label, color, _, _ in series:
        parts.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="%s" stroke-width="3"/>' %
                     (lx, top + 14, lx + 18, top + 14, color))
        parts.append('<text x="%d" y="%d" font-family="Microsoft YaHei, sans-serif" font-size="12" '
                     'fill="%s">%s</text>' % (lx + 24, top + 18, COLOR_TEXT, esc(label)))
        lx += 28 + 8 * len(label) + 26

    parts.append('<text x="%d" y="%d" font-family="Microsoft YaHei, sans-serif" font-size="12" '
                 'fill="%s" text-anchor="middle">%s</text>' %
                 (left + plot_w // 2, height - 14, COLOR_AXIS, esc(xlabel)))
    parts.append('<text transform="translate(18,%d) rotate(-90)" font-family="Microsoft YaHei, sans-serif" '
                 'font-size="12" fill="%s" text-anchor="middle">%s</text>' %
                 (top + plot_h // 2, COLOR_AXIS, esc(ylabel)))
    parts.append("</svg>")
    path.write_text("\n".join(parts), encoding="utf-8")


def fmt(v: float) -> str:
    if abs(v) >= 1000:
        return "%.0f" % v
    if abs(v) >= 100:
        return "%.1f" % v
    if abs(v) >= 10:
        return "%.2f" % v
    return "%.2f" % v


def main() -> int:
    mains = sorted(DATA.glob("roi_il_compare_*.csv"))
    m1_csv = [p for p in mains if read_frames(p)[0].get("m") == 1 and len(read_frames(p)[1]) == 20]
    m4_csv = [p for p in mains if read_frames(p)[0].get("m") == 4 and len(read_frames(p)[1]) == 20]
    if not m1_csv or not m4_csv:
        raise SystemExit("未找到 20 帧主实验 CSV（m=1 / m=4）")
    meta1, rows1 = read_frames(m1_csv[-1])
    meta4, rows4 = read_frames(m4_csv[-1])

    keys = ["vendor_il", "il_seg_40", "il_seg_4cm", "il_single"]
    names = {"vendor_il": "厂商汇总 IL", "il_seg_40": "段差 40 点",
             "il_seg_4cm": "段差 4 cm", "il_single": "单点段差"}

    lines = ["# 统计结果（自动生成）", ""]
    lines.append("主实验：m=1 共 %d 帧，m=4 共 %d 帧；ROI 原生 %s ~ %s m。"
                 % (len(rows1), len(rows4), meta1["roi"][0], meta1["roi"][1]))
    lines.append("")
    lines.append("| 量 | m=1 均值 | m=1 σ | m=1 极差 | m=4 均值 | m=4 σ | m=4 极差 | m4−m1 |")
    lines.append("|---|---|---|---|---|---|---|---|")
    for key in keys:
        v1 = [r[key] for r in rows1]
        v4 = [r[key] for r in rows4]
        lines.append("| %s | %+.4f | %.4f | %.4f | %+.4f | %.4f | %.4f | %+.4f |" %
                     (names[key], mean(v1), sd(v1), p2p(v1),
                      mean(v4), sd(v4), p2p(v4), mean(v4) - mean(v1)))
    lines.append("")
    lines.append("相关系数（厂商 IL vs 局部量）：")
    lines.append("")
    lines.append("| 量 | m=1 | m=4 |")
    lines.append("|---|---|---|")
    for key in ["il_seg_40", "il_seg_4cm", "il_single"]:
        lines.append("| %s | %+.3f | %+.3f |" %
                     (names[key], corr([r["vendor_il"] for r in rows1], [r[key] for r in rows1]),
                      corr([r["vendor_il"] for r in rows4], [r[key] for r in rows4])))
    lines.append("")
    lines.append("峰信息：m=1 峰数 %d~%d，峰电平最大 %.2f~%.2f dB；m=4 峰数 %d~%d，峰电平最大 %.2f~%.2f dB。"
                 % (min(r["vendor_peak_count"] for r in rows1), max(r["vendor_peak_count"] for r in rows1),
                    min(r["vendor_peak_level_max"] for r in rows1), max(r["vendor_peak_level_max"] for r in rows1),
                    min(r["vendor_peak_count"] for r in rows4), max(r["vendor_peak_count"] for r in rows4),
                    min(r["vendor_peak_level_max"] for r in rows4), max(r["vendor_peak_level_max"] for r in rows4)))

    # ROI 扫描
    sweep = []
    for path in sorted((DATA / "sweep").glob("*.csv")):
        meta, rows = read_frames(path)
        if not rows:
            continue
        sweep.append((meta, rows))
    if sweep:
        lines.append("")
        lines.append("## ROI 扫描（每组 5 帧，均值±σ）")
        lines.append("")
        lines.append("| ROI 原生 (m) | m=1 厂商 IL | m=4 厂商 IL | m4−m1 | roi_il_status |")
        lines.append("|---|---|---|---|---|")
        grouped = {}
        for meta, rows in sweep:
            key = (round(meta["roi"][0], 5), round(meta["roi"][1], 5))
            grouped.setdefault(key, {})[meta["m"]] = rows
        for (r0, r1), by_m in sorted(grouped.items()):
            v1 = [r["vendor_il"] for r in by_m.get(1, [])]
            v4 = [r["vendor_il"] for r in by_m.get(4, [])]
            delta = mean(v4) - mean(v1)
            status = by_m.get(1, by_m.get(4, [{}]))[0].get("vendor_roi_il_status", "")
            status = "%d" % status if isinstance(status, float) and not math.isnan(status) else "—"
            lines.append("| %.5f ~ %.5f | %+.4f ± %.4f | %+.4f ± %.4f | %+.4f | %s |" %
                         (r0, r1, mean(v1), sd(v1), mean(v4), sd(v4), delta, status))
        lines.append("")
        lines.append("注：status=3 表示 SDK 判定该 ROI 无效（不含 5.875 m 参考峰），厂商 IL 返回 NaN；"
                     "只有起点 4.88946 m 的两组 ROI 有效。")

    (HERE / "stats.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("\n".join(lines))

    # 图 1：逐帧厂商 IL
    frames = list(range(len(rows1)))
    plot_svg(HERE / "vendor_il_frames.svg", "厂商汇总 ROI IL（20 帧，缺省 ROI）", "帧序号", "IL (dB)",
             [("m=1", COLOR_M1, [(i, r["vendor_il"]) for i, r in enumerate(rows1)], False),
              ("m=4", COLOR_M4, [(i, r["vendor_il"]) for i, r in enumerate(rows4)], False)])
    del frames

    # 图 2/3：平均曲线
    try:
        axis1, levels1, n1 = load_average(RAW_M1, PITCH_M1)
        axis4, levels4, n4 = load_average(RAW_M4, PITCH_M4)
    except SystemExit as ex:
        print("跳过曲线图：", ex, flush=True)
        return 0

    def envelope(axis, levels, x0, x1):
        pts = downsample(axis, levels, 1400)
        pts = [p for p in pts if x0 <= p[0] <= x1]
        out = []
        for x, lo, hi in pts:
            out.append((x, hi))
            out.append((x, lo))
        return out

    roi0, roi1 = meta1["roi"]
    plot_svg(HERE / "curve_overlay_roi.svg",
             "ROI 内平均曲线（m=1 平均 %d 帧 / m=4 平均 %d 帧）" % (n1, n4),
             "距离 (m)", "反射电平 (dB)",
             [("m=1", COLOR_M1, envelope(axis1, levels1, roi0 - 0.05, roi1 + 0.05), False),
              ("m=4", COLOR_M4, envelope(axis4, levels4, roi0 - 0.05, roi1 + 0.05), False)],
             vlines=(roi0, roi1))
    plot_svg(HERE / "curve_overlay_full.svg",
             "全轴平均曲线（m=1 / m=4）", "距离 (m)", "反射电平 (dB)",
             [("m=1", COLOR_M1, envelope(axis1, levels1, 0, axis1[-1]), False),
              ("m=4", COLOR_M4, envelope(axis4, levels4, 0, axis4[-1]), False)],
             vlines=(roi0, roi1))

    # 图 4：厂商 IL vs ROI
    if sweep:
        labels = []
        bars1 = []
        bars4 = []
        for (r0, r1), by_m in sorted(grouped.items()):
            labels.append("%.2f~%.2f" % (r0, r1))
            bars1.append(mean([r["vendor_il"] for r in by_m.get(1, [])]))
            bars4.append(mean([r["vendor_il"] for r in by_m.get(4, [])]))
        # 用分组竖线表示（无柱状图语法，直接画两条折线更清楚）
        idx = list(range(len(labels)))
        plot_svg(HERE / "sweep_vendor_il.svg", "厂商 ROI IL 随 ROI 变化（m=1 vs m=4）", "ROI 原生 (m)",
                 "厂商 IL (dB)",
                 [("m=1", COLOR_M1, [(i, v) for i, v in zip(idx, bars1)], False),
                  ("m=4", COLOR_M4, [(i, v) for i, v in zip(idx, bars4)], False)],
                 xlim=(-0.5, len(labels) - 0.5), x_ticks=labels)

    # 图 5：厂商 IL vs 局部段差散点
    plot_svg(HERE / "local_vs_vendor.svg", "厂商 IL 与 40 点段差（散点）", "40 点段差 (dB)", "厂商 IL (dB)",
             [("m=1", COLOR_M1, [(r["il_seg_40"], r["vendor_il"]) for r in rows1], False),
              ("m=4", COLOR_M4, [(r["il_seg_40"], r["vendor_il"]) for r in rows4], False)])

    print("图已生成：vendor_il_frames.svg / curve_overlay_roi.svg / curve_overlay_full.svg / sweep_vendor_il.svg / local_vs_vendor.svg")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
