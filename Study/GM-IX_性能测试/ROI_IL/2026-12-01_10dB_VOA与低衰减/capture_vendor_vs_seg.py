#!/usr/bin/env python3
"""ROI IL 对比采集：取样点数 0（厂商 SDK 汇总值）vs 取样点数 100（段差法自算）。

固定：时间平均 n=4。
状态一（取样点数 0）：空间平均 m=1、m=4，各 8 个就绪帧，读厂商 summary.insertion_loss_db
状态二（取样点数 100）：m=1，8 个就绪帧，自算首/尾各 100 点均值差

ROI 用界面 DUT 坐标传入（脚本自动加内部参考 1.08946 m）。

用法（仓库根目录）：
  python Study/ROI-IL/capture_vendor_vs_seg.py --roi-dut 1.5 2.5 --tag attenuator10db
  python Study/ROI-IL/capture_vendor_vs_seg.py --roi-dut 5.0 11.5 --tag lowloss
"""
from __future__ import annotations

import argparse
import ctypes
import datetime as dt
import math
import os
import statistics
import sys
import time
from array import array
from ctypes import POINTER, c_char_p, c_double, c_int32, c_size_t, c_uint32, c_void_p
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SDK = REPO / "references" / "YinXun_2" / "customer"
RAW_ROOT = REPO / "devices" / "yinxun2" / "capture"
OUT_DIR = REPO / "Study" / "ROI-IL" / "data"

REFERENCE_M = 1.08946
ROI_DUT = (1.50, 2.50)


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
    def __init__(self):
        self._dll_dir = os.add_dll_directory(str(SDK / "acquisition" / "bin"))
        self.dll = ctypes.WinDLL(str(SDK / "ocs_measurement.dll"))
        self.open_device = self.dll.ocs_open_device
        self.open_device.argtypes = [c_char_p, c_uint32, c_uint32, POINTER(c_void_p), c_char_p, c_size_t]
        self.open_device.restype = c_int32
        self.set_roi = self.dll.ocs_set_analysis_roi
        self.set_roi.argtypes = [c_void_p, c_double, c_double, c_char_p, c_size_t]
        self.set_roi.restype = c_int32
        self.acquire = self.dll.ocs_acquire_measurement_v4
        self.acquire.argtypes = [c_void_p, POINTER(OcsResultV4), c_char_p, c_size_t]
        self.acquire.restype = c_int32
        self.release = self.dll.ocs_release_result_v4
        self.release.argtypes = [POINTER(OcsResultV4)]
        self.release.restype = None
        self.close_device = self.dll.ocs_close_device
        self.close_device.argtypes = [POINTER(c_void_p)]
        self.close_device.restype = None
        self.err = ctypes.create_string_buffer(512)
        self.dev = c_void_p()

    def open(self, m: int, n: int, roi_start: float, roi_end: float) -> None:
        bin_dir = str(SDK / "acquisition" / "bin")
        rc = self.open_device(bin_dir.encode("utf-8"), m, n, ctypes.byref(self.dev),
                              self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_open_device rc=%d: %s" % (rc, self._error()))
        rc = self.set_roi(self.dev, roi_start, roi_end, self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_set_analysis_roi rc=%d: %s" % (rc, self._error()))

    def _error(self) -> str:
        return self.err.value.decode("utf-8", "replace")

    def acquire_copy(self):
        res = OcsResultV4()
        rc = self.acquire(self.dev, ctypes.byref(res), self.err, ctypes.sizeof(self.err))
        if rc != 0:
            raise RuntimeError("ocs_acquire_measurement_v4 rc=%d: %s" % (rc, self._error()))
        try:
            count = res.summary.count
            axis = array("d")
            axis.frombytes(ctypes.string_at(res.summary.distance_m, count * 8))
            levels = array("d")
            levels.frombytes(ctypes.string_at(res.summary.reflection_db, count * 8))
            peaks = []
            for i in range(res.peak_count):
                p = res.peaks[i]
                peaks.append((p.distance_m, p.peak_level_db, p.insertion_loss_db))
            meta = {
                "avg_count": int(res.spectrum_average_count),
                "ready": int(res.spectrum_average_ready),
                "vendor_il": float(res.summary.insertion_loss_db),
                "vendor_rl": float(res.summary.return_loss_db),
                "vendor_loss_status": int(res.summary.loss_status),
                "vendor_roi_il_status": int(res.roi_il_status),
                "vendor_roi_rl_status": int(res.roi_rl_status),
                "vendor_peak_count": len(peaks),
                "vendor_peak_il_max": max((p[2] for p in peaks), default=float("nan")),
                "vendor_peak_il_min": min((p[2] for p in peaks), default=float("nan")),
                "vendor_peak_level_max": max((p[1] for p in peaks), default=float("nan")),
            }
            return axis, levels, peaks, meta
        finally:
            self.release(ctypes.byref(res))

    def close(self) -> None:
        self.close_device(ctypes.byref(self.dev))


def bounds(axis, start, end):
    n = len(axis)
    lo, hi = 0, n
    while lo < hi:
        mid = (lo + hi) // 2
        if axis[mid] < start:
            lo = mid + 1
        else:
            hi = mid
    first = lo
    lo, hi = 0, n
    while lo < hi:
        mid = (lo + hi) // 2
        if axis[mid] <= end:
            lo = mid + 1
        else:
            hi = mid
    return first, lo - 1


def mean(x):
    return sum(x) / len(x)


def sd(x):
    return statistics.stdev(x) if len(x) > 1 else float("nan")


def run_state(name: str, m: int, n: int, frames: int, window: int, raw_dir: Path,
              timeout_s: float, roi_start: float, roi_end: float):
    sdk = Sdk()
    sdk.open(m, n, roi_start, roi_end)
    rows = []
    try:
        while len(rows) < frames:
            deadline = time.perf_counter() + timeout_s
            axis = levels = peaks = meta = None
            while time.perf_counter() < deadline:
                axis, levels, peaks, meta = sdk.acquire_copy()
                if meta["ready"] == 1:
                    break
            if meta is None or meta["ready"] != 1:
                raise RuntimeError("等待就绪帧超时")
            first, last = bounds(axis, roi_start, roi_end)
            if last - first + 1 < 2 * window:
                raise RuntimeError("ROI 点数不足 %d" % (2 * window))
            head = mean(levels[first:first + window])
            tail = mean(levels[last - window + 1:last + 1])
            idx = len(rows)
            (raw_dir / ("%s_%03d.bin" % (name, idx))).write_bytes(levels.tobytes())
            rows.append({
                "state": name,
                "m": m,
                "n": n,
                "frame": idx,
                "utc": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                "avg_count": meta["avg_count"],
                "ready": meta["ready"],
                "points": len(levels),
                "pitch_m": axis[1] - axis[0],
                "roi_native_start_m": roi_start,
                "roi_native_end_m": roi_end,
                "idx_first": first,
                "idx_last": last,
                "head_100": head,
                "tail_100": tail,
                "il_seg_100": head - tail,
                "vendor_il": meta["vendor_il"],
                "vendor_rl": meta["vendor_rl"],
                "vendor_peak_count": meta["vendor_peak_count"],
                "vendor_peak_il_min": meta["vendor_peak_il_min"],
                "vendor_peak_il_max": meta["vendor_peak_il_max"],
                "vendor_peak_level_max": meta["vendor_peak_level_max"],
                "vendor_loss_status": meta["vendor_loss_status"],
                "vendor_roi_il_status": meta["vendor_roi_il_status"],
                "vendor_roi_rl_status": meta["vendor_roi_rl_status"],
            })
            print("[%s] frame %d: vendor=%+0.3f  seg100=%+0.3f" %
                  (name, idx, meta["vendor_il"], head - tail))
    finally:
        sdk.close()
    return rows


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--frames", type=int, default=8)
    ap.add_argument("--n", type=int, default=4)
    ap.add_argument("--window", type=int, default=100)
    ap.add_argument("--timeout-s", type=float, default=60.0)
    ap.add_argument("--roi-dut", type=float, nargs=2, default=list(ROI_DUT),
                    help="ROI 界面 DUT 坐标（米），脚本自动加内部参考 1.08946 m")
    ap.add_argument("--tag", default="retest", help="输出文件/目录后缀")
    args = ap.parse_args()

    roi_dut = (args.roi_dut[0], args.roi_dut[1])
    roi_start = roi_dut[0] + REFERENCE_M
    roi_end = roi_dut[1] + REFERENCE_M

    stamp = dt.datetime.now().strftime("%Y%m%d_%H%M%S")
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    raw_dir = RAW_ROOT / ("roi_il_%s_%s" % (args.tag, stamp))
    raw_dir.mkdir(parents=True, exist_ok=True)

    rows = []
    rows += run_state("state1_m1", 1, args.n, args.frames, args.window, raw_dir,
                      args.timeout_s, roi_start, roi_end)
    rows += run_state("state1_m4", 4, args.n, args.frames, args.window, raw_dir,
                      args.timeout_s, roi_start, roi_end)
    rows += run_state("state2_m1", 1, args.n, args.frames, args.window, raw_dir,
                      args.timeout_s, roi_start, roi_end)

    csv_path = OUT_DIR / ("roi_il_%s_%s.csv" % (args.tag, stamp))
    cols = list(rows[0].keys())
    with open(csv_path, "w", encoding="utf-8", newline="") as f:
        f.write("# device=YinXun_2(GM-IX) n=%d roi_dut=[%.2f,%.2f] roi_native=[%.5f,%.5f] window=%d raw_dir=%s\n" %
                (args.n, roi_dut[0], roi_dut[1], roi_start, roi_end, args.window, raw_dir))
        f.write(",".join(cols) + "\n")
        for r in rows:
            f.write(",".join(("%.6f" % r[c]) if isinstance(r[c], float) else str(r[c]) for c in cols) + "\n")

    print("\n=== 汇总（每项 %d 帧）===" % args.frames)
    for state in ("state1_m1", "state1_m4", "state2_m1"):
        sel = [r for r in rows if r["state"] == state]
        v = [r["vendor_il"] for r in sel]
        s = [r["il_seg_100"] for r in sel]
        print("%-10s vendor: mean %+0.4f std %0.4f p2p %0.4f | seg100: mean %+0.4f std %0.4f" %
              (state, mean(v), sd(v), max(v) - min(v), mean(s), sd(s)))
    print("CSV:", csv_path)
    print("RAW:", raw_dir)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
