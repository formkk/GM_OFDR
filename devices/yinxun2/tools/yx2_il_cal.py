#!/usr/bin/env python3
"""映讯_2 IL 标定：衰减器扫描 -> dB 刻度 alpha。

读取 capture 目录下 att_* 子目录的 baseline_m1_n4_mean.bin，
跟踪 2 m UPC 端面峰，按
    L = 端面积分功率(dB) - 内部参考积分功率(dB)
对衰减量 A 做线性拟合，alpha = -slope / 2。

只依赖标准库。用法：
  python devices/yinxun2/tools/yx2_il_cal.py
  python devices/yinxun2/tools/yx2_il_cal.py --root <capture dir>
"""
from __future__ import annotations

import argparse
import array
import json
import math
import re
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
DEFAULT_ROOT = REPO / "devices" / "yinxun2" / "capture" / "ilcal_20261117"
REF_WINDOW_M = (1.00, 1.20)
END_WINDOW_M = (5.78, 5.98)
DIR_PATTERN = re.compile(r"^att_(\d+(?:\.\d+)?)(_rev)?$")


def load_point(directory: Path):
    meta = json.loads((directory / "baseline_m1_n4_meta.json").read_text(encoding="utf-8"))
    count = int(meta["count"])
    step = float(meta["step_m"])
    levels = array.array("d")
    with (directory / "baseline_m1_n4_mean.bin").open("rb") as f:
        levels.fromfile(f, count)
    return levels, step, meta


def integrated_db(levels, step: float, window) -> float:
    i0 = max(0, int(round(window[0] / step)))
    i1 = min(len(levels) - 1, int(round(window[1] / step)))
    power = math.fsum(10.0 ** (levels[i] / 10.0) for i in range(i0, i1 + 1))
    return 10.0 * math.log10(power)


def linfit(xs, ys):
    n = len(xs)
    mx = sum(xs) / n
    my = sum(ys) / n
    sxx = sum((x - mx) ** 2 for x in xs)
    sxy = sum((x - mx) * (y - my) for x, y in zip(xs, ys))
    slope = sxy / sxx
    intercept = my - slope * mx
    ss_tot = sum((y - my) ** 2 for y in ys)
    ss_res = sum((y - (intercept + slope * x)) ** 2 for x, y in zip(xs, ys))
    r2 = 1.0 - ss_res / ss_tot if ss_tot else 1.0
    resid_std = (ss_res / (n - 2)) ** 0.5 if n > 2 else 0.0
    slope_se = ((ss_res / (n - 2)) / sxx) ** 0.5 if n > 2 else 0.0
    return {
        "n": n,
        "slope_db_per_db": slope,
        "intercept_db": intercept,
        "alpha": -slope / 2.0,
        "alpha_std_error": slope_se / 2.0,
        "r2": r2,
        "residual_std_db": resid_std,
    }


def collect(root: Path):
    points = []
    for directory in sorted(root.iterdir()):
        match = DIR_PATTERN.match(directory.name)
        if not match or not directory.is_dir():
            continue
        attenuation = float(match.group(1))
        reverse = bool(match.group(2))
        levels, step, meta = load_point(directory)
        ref_db = integrated_db(levels, step, REF_WINDOW_M)
        end_db = integrated_db(levels, step, END_WINDOW_M)
        points.append({
            "dir": directory.name,
            "a_db": attenuation,
            "direction": "reverse" if reverse else "forward",
            "frames_ready": meta.get("frames_ready"),
            "ref_int_db": ref_db,
            "end_int_db": end_db,
            "end_minus_ref_db": end_db - ref_db,
        })
    return points


def fit_group(points):
    return linfit([p["a_db"] for p in points],
                  [p["end_minus_ref_db"] for p in points])


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(DEFAULT_ROOT))
    parser.add_argument("--out", default=None)
    args = parser.parse_args()
    root = Path(args.root)
    out = Path(args.out) if args.out else root / "il_calibration_20261117.json"

    points = collect(root)
    if len(points) < 3:
        print("点数不足：%d" % len(points))
        return 2

    forward = [p for p in points if p["direction"] == "forward"]
    reverse = [p for p in points if p["direction"] == "reverse"]
    fit_all = fit_group(points)
    fit_forward = fit_group(forward) if len(forward) >= 3 else None
    fit_reverse = fit_group(reverse) if len(reverse) >= 3 else None

    for point in points:
        predicted = fit_all["intercept_db"] + fit_all["slope_db_per_db"] * point["a_db"]
        point["residual_db"] = point["end_minus_ref_db"] - predicted

    pairs = {}
    for a in sorted({p["a_db"] for p in points}):
        fwd = [p for p in forward if p["a_db"] == a]
        rev = [p for p in reverse if p["a_db"] == a]
        if fwd and rev:
            pairs[str(a)] = rev[0]["end_minus_ref_db"] - fwd[0]["end_minus_ref_db"]

    alpha_repeat = None
    if fit_forward and fit_reverse:
        alpha_repeat = abs(fit_forward["alpha"] - fit_reverse["alpha"])

    acceptance = {
        "alpha_within_1pm0.03": abs(fit_all["alpha"] - 1.0) <= 0.03,
        "r2_ge_0.999": fit_all["r2"] >= 0.999,
        "max_forward_reverse_diff_le_0.1_db": (
            max(abs(v) for v in pairs.values()) <= 0.1 if pairs else None
        ),
        "alpha_repeatability_le_0.02": (
            alpha_repeat <= 0.02 if alpha_repeat is not None else None
        ),
    }

    result = {
        "device": "YinXun_2",
        "date": "2026-11-17",
        "wavelength_nm": 1310,
        "attenuator": {"model": "EXFO FVA-3150", "sn": "63468882"},
        "metric": "10log10(sum(10^(L/10)) over 5.78-5.98 m) - "
                  "10log10(sum(10^(L/10)) over 1.00-1.20 m)",
        "windows_m": {"reference": list(REF_WINDOW_M), "end_face": list(END_WINDOW_M)},
        "points": points,
        "fit_all": fit_all,
        "fit_forward": fit_forward,
        "fit_reverse": fit_reverse,
        "forward_reverse_diff_db": pairs,
        "alpha_repeatability": alpha_repeat,
        "acceptance": acceptance,
    }
    out.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")

    print("dir            A(dB)  L(end-ref)dB  residual(dB)")
    for point in points:
        print("%-14s %5.1f  %10.3f  %+8.3f" % (
            point["dir"], point["a_db"], point["end_minus_ref_db"], point["residual_db"]))
    print()
    print("all      alpha=%.4f +/- %.4f  R2=%.6f  slope=%.4f" % (
        fit_all["alpha"], fit_all["alpha_std_error"], fit_all["r2"],
        fit_all["slope_db_per_db"]))
    if fit_forward:
        print("forward  alpha=%.4f  R2=%.6f" % (fit_forward["alpha"], fit_forward["r2"]))
    if fit_reverse:
        print("reverse  alpha=%.4f  R2=%.6f" % (fit_reverse["alpha"], fit_reverse["r2"]))
    if pairs:
        print("fwd/rev diff: " + ", ".join("%s dB: %+.3f" % (k, v) for k, v in pairs.items()))
    print("acceptance: " + json.dumps(acceptance, ensure_ascii=False))
    print("saved to " + str(out))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
