from pathlib import Path

import numpy as np

ROOT = Path(r"c:\Mycode\GM-OFDR\devices\yinxun2\capture\roi_il_retest_20261201_152449")
OUT = Path(r"c:\Mycode\GM-OFDR\Study\GM-IX_底噪抖动_2026-12-07\10db_4frames")
PITCH = 0.0004258363425773126
START, END = 5636, 6659

levels = np.fromfile(ROOT / "state1_m1_000.bin", dtype="<f8")[START:END + 1] - 90.0
xs = np.arange(len(levels)) * PITCH
dist0 = START * PITCH
lo, hi = float(levels.min()) - 0.8, float(levels.max()) + 0.8
mean = float(levels.mean())
dev = np.abs(levels - mean)
avg = float(dev.mean())
p95 = float(np.percentile(dev, 95))
mx = float(levels.max() - levels.min())

W, H = 1400, 380
L, R, T, B = 70, 24, 62, 52
pw, ph = W - L - R, H - T - B


def px(t):
    return L + pw * t / xs[-1]


def py(v):
    return T + ph * (hi - v) / (hi - lo)


svg = []
svg.append('<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d" '
           'font-family="Segoe UI, Microsoft YaHei, sans-serif">' % (W, H, W, H))
svg.append('<rect width="100%" height="100%" fill="#ffffff"/>')
svg.append('<text x="%d" y="30" font-size="16" font-weight="600" fill="#111827">'
           '台阶前段 1024 点（0.436 m），第 0 帧（显示电平）</text>' % L)
for k in range(5):
    v = lo + (hi - lo) * k / 4
    y = py(v)
    svg.append('<line x1="%d" y1="%.1f" x2="%d" y2="%.1f" stroke="#E5E7EB"/>' % (L, y, L + pw, y))
    svg.append('<text x="%d" y="%.1f" font-size="11" fill="#6B7280" text-anchor="end">%.1f</text>'
               % (L - 8, y + 4, v))
for k in range(5):
    t = xs[-1] * k / 4
    svg.append('<text x="%.1f" y="%d" font-size="11" fill="#6B7280" text-anchor="middle">%.3f</text>'
               % (px(t), T + ph + 18, dist0 + t))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9CA3AF"/>' % (L, T + ph, L + pw, T + ph))
svg.append('<line x1="%d" y1="%d" x2="%d" y2="%d" stroke="#9CA3AF"/>' % (L, T, L, T + ph))
svg.append('<text x="%d" y="%d" font-size="11" fill="#6B7280" text-anchor="middle">距离 (m)</text>'
           % (L + pw // 2, H - 12))
svg.append('<text x="14" y="%d" font-size="11" fill="#6B7280" transform="rotate(-90 14 %d)" '
           'text-anchor="middle">显示电平 (dB)</text>' % (T + ph // 2, T + ph // 2))

pts = " ".join("%.1f,%.1f" % (px(a), py(float(b))) for a, b in zip(xs, levels))
svg.append('<polyline fill="none" stroke="#1F4FA8" stroke-width="0.7" points="%s"/>' % pts)
svg.append('<rect x="%d" y="%d" width="200" height="76" fill="#ffffff" opacity="0.9" rx="3"/>'
           % (L + pw - 210, T + 6))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">均值 %.2f dB</text>' % (L + pw - 200, T + 22, mean))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">平均抖动 %.2f dB</text>' % (L + pw - 200, T + 40, avg))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">95%% 抖动幅度 %.2f dB</text>' % (L + pw - 200, T + 58, p95))
svg.append('<text x="%d" y="%d" font-size="12" fill="#111827">帧内最大抖动幅度 %.2f dB</text>' % (L + pw - 200, T + 76, mx))
svg.append('</svg>')
out = OUT / "pre_segment.svg"
out.write_text("\n".join(svg), encoding="utf-8")
print(out)
