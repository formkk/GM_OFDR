#!/usr/bin/env python3
"""映讯_2（YinXun_2）OFDR SDK 探针与无 DUT 基线采集。

Windows x64 + Python 3.8+，只依赖标准库 ctypes。
SDK 包默认路径：references/YinXun_2/customer（见该目录 README.md）。

用法：
  python devices/yinxun2/tools/yx2_probe.py probe --frames 3
  python devices/yinxun2/tools/yx2_probe.py sweep
  python devices/yinxun2/tools/yx2_probe.py baseline --m 1 --n 10 --frames 100
"""
from __future__ import annotations

import argparse
import ctypes
import json
import os
import statistics
import sys
import time
from array import array
from ctypes import POINTER, c_char_p, c_double, c_int32, c_size_t, c_uint32, c_void_p
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
DEFAULT_SDK = REPO / "references" / "YinXun_2" / "customer"
DEFAULT_OUT = REPO / "devices" / "yinxun2" / "capture"


class OcsResult(ctypes.Structure):
    _fields_ = [
        ("count", c_size_t),
        ("distance_m", POINTER(c_double)),
        ("reflection_db", POINTER(c_double)),
        ("peak_distance_m", c_double),
        ("insertion_loss_db", c_double),
        ("return_loss_db", c_double),
        ("loss_status", c_int32),
    ]


class OcsPeakResult(ctypes.Structure):
    _fields_ = [
        ("distance_m", c_double),
        ("peak_level_db", c_double),
        ("insertion_loss_db", c_double),
        ("return_loss_db", c_double),
        ("loss_status", c_int32),
        ("il_status", c_int32),
        ("rl_status", c_int32),
    ]


class OcsResultV4(ctypes.Structure):
    _fields_ = [
        ("summary", OcsResult),
        ("peak_count", c_size_t),
        ("peaks", POINTER(OcsPeakResult)),
        ("spectrum_average_count", c_uint32),
        ("spectrum_average_ready", c_uint32),
        ("roi_il_status", c_int32),
        ("roi_rl_status", c_int32),
    ]


class Sdk:
    def __init__(self, sdk_dir: Path):
        self.bin = str(sdk_dir / "acquisition" / "bin")
        self._dll_dir = os.add_dll_directory(self.bin)
        self.dll = ctypes.WinDLL(str(sdk_dir / "ocs_measurement.dll"))
        self.open_device = self.dll.ocs_open_device
        self.open_device.argtypes = [c_char_p, c_uint32, c_uint32, POINTER(c_void_p), c_char_p, c_size_t]
        self.open_device.restype = c_int32
        self.set_roi = self.dll.ocs_set_analysis_roi
        self.set_roi.argtypes = [c_void_p, c_double, c_double, c_char_p, c_size_t]
        self.set_roi.restype = c_int32
        self.acquire = self.dll.ocs_acquire_measurement_v4
        self.acquire.argtypes = [c_void_p, POINTER(OcsResultV4), c_char_p, c_size_t]
        self.acquire.restype = c_int32
        self.release_fn = self.dll.ocs_release_result_v4
        self.release_fn.argtypes = [POINTER(OcsResultV4)]
        self.release_fn.restype = None
        self.close_device = self.dll.ocs_close_device
        self.close_device.argtypes = [POINTER(c_void_p)]
        self.close_device.restype = None
        self.err = ctypes.create_string_buffer(512)
        self.dev = c_void_p()

    def open(self, m: int, n: int, roi_start: float, roi_end: float) -> None:
        rc = self.open_device(self.bin.encode("utf-8"), m, n, ctypes.byref(self.dev),
                              self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_open_device rc=%d: %s" % (rc, self._error()))
        rc = self.set_roi(self.dev, roi_start, roi_end, self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_set_analysis_roi rc=%d: %s" % (rc, self._error()))

    def _error(self) -> str:
        return self.err.value.decode("utf-8", "replace")

    def close(self) -> None:
        self.close_device(ctypes.byref(self.dev))

    def acquire_copy(self):
        res = OcsResultV4()
        rc = self.acquire(self.dev, ctypes.byref(res), self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_acquire_measurement_v4 rc=%d: %s" % (rc, self._error()))
        count = res.summary.count
        axis = array("d")
        axis.frombytes(ctypes.string_at(res.summary.distance_m, count * 8))
        levels = array("d")
        levels.frombytes(ctypes.string_at(res.summary.reflection_db, count * 8))
        peaks = []
        for i in range(res.peak_count):
            p = res.peaks[i]
            peaks.append({
                "distance_m": p.distance_m,
                "level_db": p.peak_level_db,
                "il_db": p.insertion_loss_db,
                "rl_db": p.return_loss_db,
                "loss_status": p.loss_status,
            })
        summary = {
            "peak_distance_m": res.summary.peak_distance_m,
            "il_db": res.summary.insertion_loss_db,
            "rl_db": res.summary.return_loss_db,
            "loss_status": res.summary.loss_status,
        }
        meta = {
            "average_count": int(res.spectrum_average_count),
            "average_ready": int(res.spectrum_average_ready),
            "roi_il_status": int(res.roi_il_status),
            "roi_rl_status": int(res.roi_rl_status),
        }
        self.release_fn(ctypes.byref(res))
        return axis, levels, peaks, summary, meta


def step_of(axis: array) -> float:
    return statistics.median([axis[i + 1] - axis[i] for i in range(len(axis) - 1)])


def find_peaks(levels, step, margin_db, gap_mm):
    margin = int(round((gap_mm / 1000.0) / step))
    threshold = statistics.median(levels) + margin_db
    segs = []
    i = 0
    n = len(levels)
    while i < n:
        if levels[i] <= threshold:
            i += 1
            continue
        s = i
        e = i
        while e + 1 < n and levels[e + 1] > threshold:
            e += 1
        segs.append((s, e))
        i = e + 1
    if not segs:
        return [], threshold
    merged = []
    cs, ce = segs[0]
    for s, e in segs[1:]:
        if s - ce - 1 > margin:
            merged.append((cs, ce))
            cs, ce = s, e
        else:
            ce = e
    merged.append((cs, ce))
    out = []
    for s, e in merged:
        mx = max(range(s, e + 1), key=lambda j: levels[j])
        out.append((mx, mx * step, levels[mx], e - s + 1))
    return out, threshold


def cmd_probe(sdk: Sdk, args) -> int:
    sdk.open(args.m, args.n, args.roi[0], args.roi[1])
    records = []
    try:
        for frame in range(args.frames):
            axis, levels, peaks, summary, meta = sdk.acquire_copy()
            step = step_of(axis)
            diffs = [axis[i + 1] - axis[i] for i in range(len(axis) - 1)]
            dev = max(abs(d - step) for d in diffs)
            ours, threshold = find_peaks(levels, step, args.margin, args.gap_mm)
            records.append({
                "frame": frame + 1,
                "count": len(levels),
                "axis_start_m": axis[0],
                "axis_step_m": step,
                "axis_end_m": axis[-1],
                "axis_step_max_deviation_m": dev,
                "level_min_db": min(levels),
                "level_max_db": max(levels),
                "level_median_db": statistics.median(levels),
                "vendor_peak_count": len(peaks),
                "vendor_peaks": peaks,
                "vendor_summary": summary,
                "vendor_meta": meta,
                "self_peak_count": len(ours),
                "self_threshold_db": threshold,
                "self_peaks": [{"distance_m": d, "level_db": db, "width": w} for _, d, db, w in ours],
            })
    finally:
        sdk.close()
    if args.out_json:
        Path(args.out_json).write_text(json.dumps(records, ensure_ascii=False, indent=2), encoding="utf-8")
    else:
        for record in records:
            print(json.dumps(record, ensure_ascii=False, indent=2))
    return 0


def cmd_sweep(sdk: Sdk, args) -> int:
    sdk.open(args.m, args.n, args.roi[0], args.roi[1])
    try:
        axis, levels, _, _, _ = sdk.acquire_copy()
    finally:
        sdk.close()
    step = step_of(axis)
    print("margin | startOffsetM -> peak counts (mergeGap mm: 2,5,9.25,15,20)")
    for offset in (0.0, 0.05, 0.1, 0.5, 1.0):
        i0 = int(round(offset / step))
        sub = levels[i0:]
        sub_med = statistics.median(sub)
        row = []
        for margin in (10, 15, 20, 25, 30, 35, 40, 45):
            cells = []
            for gap_mm in (2, 5, 9.25, 15, 20):
                gap = int(round((gap_mm / 1000.0) / step))
                segs = []
                i = 0
                n = len(sub)
                while i < n:
                    if sub[i] <= sub_med + margin:
                        i += 1
                        continue
                    s = i
                    e = i
                    while e + 1 < n and sub[e + 1] > sub_med + margin:
                        e += 1
                    segs.append((s, e))
                    i = e + 1
                merged = 0
                if segs:
                    merged = 1
                    ce = segs[0][1]
                    for s, e in segs[1:]:
                        if s - ce - 1 > gap:
                            merged += 1
                        ce = e
                cells.append(merged)
            row.append("%ddB:%s" % (margin, cells))
        print("offset=%.2f m: %s" % (offset, " ".join(row)))
    return 0


def cmd_baseline(sdk: Sdk, args) -> int:
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    sdk.open(args.m, args.n, args.roi[0], args.roi[1])
    mean = None
    m2 = None
    count = 0
    step = None
    ready = 0
    pattern = []
    ready_peaks = []
    ready_ils = []
    ready_rls = []
    acquire_ms = []
    try:
        for frame in range(args.frames):
            t0 = time.perf_counter()
            axis, levels, _, summary, meta = sdk.acquire_copy()
            acquire_ms.append((time.perf_counter() - t0) * 1000.0)
            if frame < 25:
                pattern.append((frame + 1, meta["average_count"], meta["average_ready"]))
            if count == 0:
                count = len(levels)
                step = step_of(axis)
                mean = array("d", bytes(8 * count))
                m2 = array("d", bytes(8 * count))
            if meta["average_ready"]:
                ready += 1
                for i in range(count):
                    d = levels[i] - mean[i]
                    mean[i] += d / ready
                    m2[i] += d * (levels[i] - mean[i])
                ready_peaks.append(summary["peak_distance_m"])
                ready_ils.append(summary["il_db"])
                ready_rls.append(summary["rl_db"])
    finally:
        sdk.close()

    if ready < 2:
        print("可用 ready 帧不足（%d），请增大 --frames 或检查 ROI/n 设置" % ready, file=sys.stderr)
        return 2

    std = array("d", bytes(8 * count))
    for i in range(count):
        std[i] = (m2[i] / (ready - 1)) ** 0.5

    def region(a, b):
        i0 = max(0, int(round(a / step)))
        i1 = min(count - 1, int(round(b / step)))
        seg = std[i0:i1 + 1]
        return sum(seg) / len(seg), max(seg)

    q_mean, q_max = region(20.0, 60.0)
    p_mean, p_max = region(0.5, 1.5)
    name = "baseline_m%d_n%d" % (args.m, args.n)
    with open(out / (name + "_mean.bin"), "wb") as f:
        mean.tofile(f)
    with open(out / (name + "_std.bin"), "wb") as f:
        std.tofile(f)

    pi0 = int(round(0.9 / step))
    pi1 = int(round(1.3 / step))
    peak_idx = max(range(pi0, pi1 + 1), key=lambda i: mean[i])
    qi0 = int(round(20.0 / step))
    qi1 = int(round(60.0 / step))
    noise = statistics.median(mean[qi0:qi1 + 1])

    def stddev(vals):
        mu = sum(vals) / len(vals)
        return (sum((v - mu) ** 2 for v in vals) / len(vals)) ** 0.5

    meta = {
        "device": "YinXun_2",
        "note": args.note,
        "sdk_dir": str(args.sdk),
        "spatial_m": args.m,
        "temporal_n": args.n,
        "roi_m": [args.roi[0], args.roi[1]],
        "count": count,
        "step_m": step,
        "range_m": [0.0, step * (count - 1)],
        "frames_total": args.frames,
        "frames_ready": ready,
        "acquire_ms_mean": sum(acquire_ms) / len(acquire_ms),
        "reference_peak_m": peak_idx * step,
        "reference_peak_level_db": mean[peak_idx],
        "quiet_median_db_20_60m": noise,
        "peak_to_noise_db": mean[peak_idx] - noise,
        "main_peak_std_m": stddev(ready_peaks),
        "roi_il_mean_db": sum(ready_ils) / len(ready_ils),
        "roi_il_std_db": stddev(ready_ils),
        "roi_rl_mean_db": sum(ready_rls) / len(ready_rls),
        "roi_rl_std_db": stddev(ready_rls),
        "point_std_db": {
            "all_mean": sum(std) / count,
            "quiet20_60_mean": q_mean,
            "quiet20_60_max": q_max,
            "peak0.5_1.5_mean": p_mean,
            "peak0.5_1.5_max": p_max,
        },
    }
    with open(out / (name + "_meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)
    print("pattern(frame, avg_count, ready), first 25:", pattern)
    print(json.dumps(meta, ensure_ascii=False, indent=2))
    print("saved to", out)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="YinXun_2 OFDR SDK probe / baseline")
    parser.add_argument("--sdk", type=Path, default=DEFAULT_SDK, help="厂商 SDK 目录（含 ocs_measurement.dll）")
    sub = parser.add_subparsers(dest="command", required=True)

    p_probe = sub.add_parser("probe", help="单帧/多帧探针：轴、电平、厂商峰、自算峰")
    p_probe.add_argument("--m", type=int, default=1)
    p_probe.add_argument("--n", type=int, default=1)
    p_probe.add_argument("--roi", type=float, nargs=2, default=(0.0, 20.0))
    p_probe.add_argument("--frames", type=int, default=3)
    p_probe.add_argument("--margin", type=float, default=30.0)
    p_probe.add_argument("--gap-mm", type=float, default=9.25)
    p_probe.add_argument("--out-json", type=Path, default=None, help="把结果写到 JSON 文件（自动化用）")
    p_probe.set_defaults(func=cmd_probe)

    p_sweep = sub.add_parser("sweep", help="阈值/合并间距/起始偏移扫描")
    p_sweep.add_argument("--m", type=int, default=1)
    p_sweep.add_argument("--n", type=int, default=1)
    p_sweep.add_argument("--roi", type=float, nargs=2, default=(0.0, 20.0))
    p_sweep.set_defaults(func=cmd_sweep)

    p_base = sub.add_parser("baseline", help="多帧基线：只统计 ready 帧，输出 mean/std/meta")
    p_base.add_argument("--m", type=int, default=1)
    p_base.add_argument("--n", type=int, default=10)
    p_base.add_argument("--roi", type=float, nargs=2, default=(0.0, 20.0))
    p_base.add_argument("--frames", type=int, default=100)
    p_base.add_argument("--out", type=Path, default=DEFAULT_OUT)
    p_base.add_argument("--note", default="", help="写入 meta 的光路/状态说明")
    p_base.set_defaults(func=cmd_baseline)

    args = parser.parse_args()
    sdk = Sdk(args.sdk)
    return args.func(sdk, args)


if __name__ == "__main__":
    raise SystemExit(main())
