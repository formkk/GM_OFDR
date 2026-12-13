import csv
from pathlib import Path

import numpy as np

ROOT = Path(r"c:\Mycode\GM-OFDR\devices\yinxun2\capture\jumpers_C01_08_C11U_C18U_1r_20261204_143108")
OUT = Path(r"c:\Mycode\GM-OFDR\Study\GM-IX_底噪抖动_2026-12-07")
CSV = OUT / "data" / "noise_jitter_segments.csv"
PITCH = 0.0004258363425773126

rows = [r for r in csv.DictReader(l for l in open(CSV, encoding="utf-8") if not l.startswith("#"))]
row = next(r for r in rows if r["path"] == "in01_out01" and r["frame"] == "frame_000" and r["zone"] == "1")
start = float(row["start_m"])
p2p = float(row["p2p_db"])
std = float(row["std_db"])
idx = int(round(start / PITCH))
levels = np.fromfile(ROOT / row["path"] / (row["frame"] + ".bin"), dtype="<f8")[idx:idx + 2048]
x = np.arange(len(levels)) * PITCH
vmin, vmax = float(levels.min()), float(levels.max())
lo, hi = vmin - 0.8, vmax + 0.8

W, H = 760, 300
L, R, T, B = 64, 20, 44, 46
pw, ph = W - L - R, H - T - B


def px(t):
    return L + pw * t / (x[-1] if x[-1] > 0 else 1)


def py(v):
    return T + ph * (hi - v) / (hi - lo)


pts = " ".join("%.1f,%.1f" % (px(a), py(b)) for a, b in zip(x, levels))
svg = []
svg.append('<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d" '
           'font-family="Segoe UI, Microsoft YaHei, sans-serif">' % (W, H, W, H))
svg.append('<rect width="100%" height="100%" fill="#ffffff"/>')
svg.append('<text x="%d" y="24" font-size="14" font-weight="600" fill="#111827">'
           '示例：in01→out01 第 0 帧，11.665~12.537 m（2048 点平缓段）</text>' % L)
for k in range(6):
    v = lo + (hi - lo) * k / 5
    y = py(v)
    svg.append('<line x1="%d" y1="%.1f" x2="%d" y2="%.1f" stroke="#e5e7eb"/>' % (L, y, L + pw, y))
    svg.append('<text x="%d" y="%.1f" font-size="11" fill="#6b7280" text-anchor="end">%.1f</text>'
               % (L - 8, y + 4, v))
for k in range(5):
    t = x[-1] * k / 4
    xx = px(t)
    svg.append('<text x="%.1f" y="%d" font-size="11" fill="#6b7280" text-anchor="middle">%.2f</text>'
               % (xx, T + ph + 18, t))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9ca3af"/>' % (L, T + ph, L + pw, T + ph))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9ca3af"/>' % (L, T, L, T + ph))
svg.append('<text x="%d" y="%d" font-size="11" fill="#6b7280" text-anchor="middle">段内距离 (m)</text>'
           % (L + pw // 2, H - 8))
svg.append('<text x="14" y="%d" font-size="11" fill="#6b7280" transform="rotate(-90 14 %d)" '
           'text-anchor="middle">反射电平 (dB)</text>' % (T + ph // 2, T + ph // 2))
svg.append('<polyline fill="none" stroke="#2f6fdb" stroke-width="0.9" points="%s"/>' % pts)
for v, color in ((vmax, "#d9822b"), (vmin, "#d9822b")):
    y = py(v)
    svg.append('<line x1="%d" y1="%.1f" x2="%d" y2="%.1f" stroke="%s" stroke-dasharray="4 3"/>'
               % (L, y, L + pw, y, color))
svg.append('<rect x="%d" y="%d" width="158" height="40" fill="#ffffff" opacity="0.88" rx="3"/>'
           % (L + pw - 160, T + 2))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">峰峰值 %.2f dB</text>'
           % (L + pw - 150, T + 16, p2p))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">段内 σ %.2f dB</text>'
           % (L + pw - 150, T + 34, std))
svg.append('</svg>')
out = OUT / "noise_jitter_example.svg"
out.write_text("\n".join(svg), encoding="utf-8")
print(out)
