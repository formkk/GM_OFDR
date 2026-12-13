from pathlib import Path

import numpy as np

ROOT = Path(r"c:\Mycode\GM-OFDR\devices\yinxun2\capture\roi_il_retest_20261201_152449")
OUT = Path(r"c:\Mycode\GM-OFDR\Study\GM-IX_底噪抖动_2026-12-07\10db_4frames")
PITCH = 0.0004258363425773126
X0_M, X1_M = 0.0, 6.2
PRE = (2.400014, 2.835644)
STEP_M = 2.95

levels = np.fromfile(ROOT / "state1_m1_000.bin", dtype="<f8") - 90.0
i0, i1 = int(round(X0_M / PITCH)), int(round(X1_M / PITCH))
dist = np.arange(i0, i1) * PITCH
seg = levels[i0:i1]
lo, hi = float(seg.min()) - 2.0, float(seg.max()) + 2.0

W, H = 1400, 400
svg = []
svg.append('<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d" '
           'font-family="Segoe UI, Microsoft YaHei, sans-serif">' % (W, H, W, H))
svg.append('<rect width="100%" height="100%" fill="#ffffff"/>')

svg.append('<text x="70" y="32" font-size="15" font-weight="600" fill="#111827">距离域取段（第 0 帧实测，显示电平）</text>')
L, R, T, B = 90, 1310, 72, 292
pw, ph = R - L, B - T


def px(d):
    return L + pw * (d - X0_M) / (X1_M - X0_M)


def py(v):
    return T + ph * (hi - v) / (hi - lo)


svg.append('<rect x="%.1f" y="%d" width="%.1f" height="%d" fill="#2E9E5B" fill-opacity="0.16"/>'
           % (px(PRE[0]), T, px(PRE[1]) - px(PRE[0]), ph))

for k in range(5):
    v = lo + (hi - lo) * k / 4
    y = py(v)
    svg.append('<line x1="%d" y1="%.1f" x2="%d" y2="%.1f" stroke="#E5E7EB"/>' % (L, y, R, y))
    svg.append('<text x="%d" y="%.1f" font-size="11" fill="#6B7280" text-anchor="end">%.0f</text>'
               % (L - 8, y + 4, v))
for d in range(0, 7):
    svg.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="#6B7280"/>' % (px(d), B, px(d), B + 5))
    svg.append('<text x="%.1f" y="%d" font-size="11" fill="#374151" text-anchor="middle">%d</text>'
               % (px(d), B + 20, d))
svg.append('<text x="%d" y="%d" font-size="11.5" fill="#6B7280" text-anchor="middle">距离 (m)</text>'
           % ((L + R) // 2, B + 40))
svg.append('<text x="16" y="%d" font-size="11.5" fill="#6B7280" transform="rotate(-90 16 %d)" '
           'text-anchor="middle">显示电平 (dB)</text>' % (T + ph // 2, T + ph // 2))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9CA3AF"/>' % (L, T + ph, R, T + ph))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9CA3AF"/>' % (L, T, L, T + ph))

pts = " ".join("%.1f,%.1f" % (px(a), py(b)) for a, b in zip(dist, seg))
svg.append('<polyline fill="none" stroke="#1F4FA8" stroke-width="0.6" points="%s"/>' % pts)

for d, color, dash in ((1.089, "#6B7280", "4 3"), (STEP_M, "#D9822B", "5 3")):
    svg.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="%s" stroke-width="1.4" stroke-dasharray="%s"/>'
               % (px(d), T, px(d), B, color, dash))
for d in PRE:
    svg.append('<line x1="%.1f" y1="%d" x2="%.1f" y2="%d" stroke="#9CA3AF" stroke-width="0.8" stroke-dasharray="3 3"/>'
               % (px(d), T, px(d), B))

svg.append('<text x="%.1f" y="%d" font-size="11.5" fill="#1F6F45" text-anchor="middle">台阶前段 2.400–2.836 m（1024 点）</text>'
           % (px((PRE[0] + PRE[1]) / 2), T - 12))
svg.append('<text x="%.1f" y="%d" font-size="11.5" fill="#4B5563" text-anchor="middle">内参考峰 1.089 m</text>'
           % (px(1.089), B + 62))
svg.append('<text x="%.1f" y="%d" font-size="11.5" fill="#B45309" text-anchor="middle">台阶 ≈2.95 m（10 dB）</text>'
           % (px(STEP_M), B + 62))
svg.append('<text x="%d" y="%d" font-size="11" fill="#6B7280">1.089 m 之前为设备内光路，不参与统计</text>'
           % (L, H - 12))

svg.append('</svg>')
out = OUT / "path_segments.svg"
out.write_text("\n".join(svg), encoding="utf-8")
print(out)
