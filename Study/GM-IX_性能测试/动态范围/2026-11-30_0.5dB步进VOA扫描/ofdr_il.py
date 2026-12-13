"""映讯 OFDR 插损扫描脚本（与 GM-IX-GE 使用同一 YinXun2 SDK）。

链路：映讯 OFDR -> 跳线 -> MAP-300 mVOA-C1（DUT，TCP 8202 器件 2）-> 跳线

流程与光功率计方案一致：
  1. VOA 置 0 dB，采 10 帧作 IL 基准
  2. 正向 1,2,5,10,20 dB，每点 10 帧
  3. 反向 20,10,5,2,1 dB，每点 10 帧
  每帧读取厂商 SDK 的 ROI 插损 insertion_loss_db。

用法：
  python ofdr_il.py --points 1,2,5,10,20 --frames 10
"""
import argparse
import csv
import ctypes
import datetime as dt
import os
import statistics
import time
from ctypes import POINTER, c_char_p, c_double, c_int32, c_size_t, c_uint32, c_void_p

from map300 import Voa

SDK_ROOT_DEFAULT = r"C:\Mycode\GM-OFDR\references\YinXun_2\customer"
DLL_NAME = "ocs_measurement.dll"


class OcsResult(ctypes.Structure):
    _fields_ = [("count", c_size_t), ("distance_m", POINTER(c_double)),
                ("reflection_db", POINTER(c_double)), ("peak_distance_m", c_double),
                ("insertion_loss_db", c_double), ("return_loss_db", c_double),
                ("loss_status", c_int32)]


class OcsPeakResult(ctypes.Structure):
    _fields_ = [("distance_m", c_double), ("peak_level_db", c_double),
                ("insertion_loss_db", c_double), ("return_loss_db", c_double),
                ("loss_status", c_int32), ("il_status", c_int32), ("rl_status", c_int32)]


class OcsResultV4(ctypes.Structure):
    _fields_ = [("summary", OcsResult), ("peak_count", c_size_t),
                ("peaks", POINTER(OcsPeakResult)), ("spectrum_average_count", c_uint32),
                ("spectrum_average_ready", c_uint32), ("roi_il_status", c_int32),
                ("roi_rl_status", c_int32)]


class Ofdr:
    """YinXun2 OFDR 设备会话。"""

    def __init__(self, sdk_root, spatial=1, temporal=4, roi_start=3.80, roi_end=11.30):
        self.bin_dir = os.path.join(sdk_root, "acquisition", "bin")
        self.dll_path = os.path.join(sdk_root, DLL_NAME)
        os.add_dll_directory(self.bin_dir)
        dll = ctypes.WinDLL(self.dll_path)
        self._open = dll.ocs_open_device
        self._open.argtypes = [c_char_p, c_uint32, c_uint32, POINTER(c_void_p), c_char_p, c_size_t]
        self._acquire = dll.ocs_acquire_measurement_v4
        self._acquire.argtypes = [c_void_p, POINTER(OcsResultV4), c_char_p, c_size_t]
        self._release = dll.ocs_release_result_v4
        self._release.argtypes = [POINTER(OcsResultV4)]
        self._close = dll.ocs_close_device
        self._close.argtypes = [POINTER(c_void_p)]
        self._set_roi = dll.ocs_set_analysis_roi
        self._set_roi.argtypes = [c_void_p, c_double, c_double, c_char_p, c_size_t]

        self._err = ctypes.create_string_buffer(512)
        self._dev = c_void_p()
        rc = self._open(self.bin_dir.encode(), spatial, temporal,
                        ctypes.byref(self._dev), self._err, ctypes.sizeof(self._err))
        if rc != 0:
            raise RuntimeError("OFDR 打开失败: " + self._err.value.decode("utf-8", "replace"))
        self.set_roi(roi_start, roi_end)

    def set_roi(self, start_m, end_m):
        rc = self._set_roi(self._dev, start_m, end_m, self._err, ctypes.sizeof(self._err))
        if rc != 0:
            raise RuntimeError("设置 ROI 失败: " + self._err.value.decode("utf-8", "replace"))

    def acquire(self, timeout=40.0):
        """等待一帧平均完成的测量，返回 dict（含曲线与厂商 ROI 汇总）。"""
        t0 = time.time()
        while time.time() - t0 < timeout:
            res = OcsResultV4()
            rc = self._acquire(self._dev, ctypes.byref(res), self._err, ctypes.sizeof(self._err))
            if rc != 0:
                msg = self._err.value.decode("utf-8", "replace")
                if "timeout" in msg.lower():  # 偶发触发超时，重试
                    time.sleep(0.2)
                    continue
                raise RuntimeError("采集失败: " + msg)
            try:
                if res.spectrum_average_ready:
                    n = res.summary.count
                    return {
                        "il_vendor": res.summary.insertion_loss_db,
                        "rl": res.summary.return_loss_db,
                        "avg": int(res.spectrum_average_count),
                        "distance": [res.summary.distance_m[i] for i in range(n)],
                        "levels": [res.summary.reflection_db[i] for i in range(n)],
                    }
            finally:
                self._release(ctypes.byref(res))
            time.sleep(0.05)
        raise TimeoutError("等待 OFDR 平均帧超时")

    def close(self):
        try:
            self._close(ctypes.byref(self._dev))
        except OSError:
            pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


def measure(ofdr, voa, args, attenuation, frames):
    voa.set_attenuation_verified(attenuation, settle=0.0)
    time.sleep(args.settle)
    # 等待 SDK 数据流稳定：连续 3 帧厂商 IL 变化小于阈值后再记录
    recent = []
    for _ in range(args.discard):
        recent.append(ofdr.acquire()["il_vendor"])
        recent = recent[-3:]
        if len(recent) == 3 and max(recent) - min(recent) < 0.05:
            break
    return [ofdr.acquire() for _ in range(frames)]


def main():
    p = argparse.ArgumentParser(description="映讯 OFDR 插损扫描")
    p.add_argument("--host", default="192.168.5.5")
    p.add_argument("--voa", type=int, default=8202)
    p.add_argument("--dev", type=int, default=2)
    p.add_argument("--points", default="1,2,5,10,20")
    p.add_argument("--frames", type=int, default=10)
    p.add_argument("--settle", type=float, default=2.0)
    p.add_argument("--discard", type=int, default=15, help="切换后最多丢弃的滞后帧数")
    p.add_argument("--spatial", type=int, default=1)
    p.add_argument("--temporal", type=int, default=4)
    p.add_argument("--roi-start", type=float, default=0.20, help="ROI 起点（含跳线，避开 0 m 前端连接器）")
    p.add_argument("--roi-end", type=float, default=11.30)
    p.add_argument("--seg-pre-start", type=float, default=1.5, help="段差法前段起点 m")
    p.add_argument("--seg-pre-end", type=float, default=2.9, help="段差法前段终点 m")
    p.add_argument("--seg-post-start", type=float, default=5.0, help="段差法后段起点 m")
    p.add_argument("--seg-post-end", type=float, default=8.5, help="段差法后段终点 m")
    p.add_argument("--sdk", default=SDK_ROOT_DEFAULT)
    args = p.parse_args()

    points = sorted(float(x) for x in args.points.split(",") if x.strip())
    up_seq, down_seq = points, list(reversed(points))

    stamp = dt.datetime.now().strftime("%Y%m%d_%H%M%S")
    out_dir = os.path.join("out", stamp)
    os.makedirs(out_dir, exist_ok=True)
    raw_path = os.path.join(out_dir, "ofdr_il_raw.csv")
    summary_path = os.path.join(out_dir, "ofdr_il_summary.csv")

    voa = Voa(args.host, args.voa, args.dev)
    print(f"VOA: {voa.idn} 端口 {args.voa} 器件 {args.dev}")
    ofdr = Ofdr(args.sdk, args.spatial, args.temporal, args.roi_start, args.roi_end)
    print(f"OFDR: 已打开  ROI {args.roi_start}~{args.roi_end} m  "
          f"空间平均 {args.spatial} m 时间平均 {args.temporal}")

    rows, summary = [], []
    try:
        voa.set_attenuation_verified(20)
        base_frames = measure(ofdr, voa, args, 0, args.frames)
        dist = base_frames[0]["distance"]
        pre_idx = [i for i, d in enumerate(dist) if args.seg_pre_start <= d <= args.seg_pre_end]
        post_idx = [i for i, d in enumerate(dist) if args.seg_post_start <= d <= args.seg_post_end]
        if not pre_idx or not post_idx:
            raise RuntimeError("段差法区间没有采样点，请检查 --seg-* 参数")

        def seg(fr):
            pre = statistics.fmean(fr["levels"][i] for i in pre_idx)
            post = statistics.fmean(fr["levels"][i] for i in post_idx)
            return pre, post

        pre0 = statistics.fmean(seg(fr)[0] for fr in base_frames)
        post0 = statistics.fmean(seg(fr)[1] for fr in base_frames)
        d0 = pre0 - post0
        print(f"段差法：前段 {args.seg_pre_start}~{args.seg_pre_end} m 均值 {pre0:.2f} dB，"
              f"后段 {args.seg_post_start}~{args.seg_post_end} m 均值 {post0:.2f} dB，基线差 {d0:.2f} dB")

        with open(raw_path, "w", newline="", encoding="utf-8-sig") as f:
            w = csv.writer(f)
            w.writerow(["时间", "方向", "设定衰减dB", "帧号", "IL_seg_dB", "pre_dB", "post_dB",
                        "IL_vendor_dB", "RL_dB", "平均次数"])
            for direction, seq in (("UP", up_seq), ("DOWN", down_seq)):
                for sp in seq:
                    frames = measure(ofdr, voa, args, sp, args.frames)
                    vals_seg = []
                    for i, fr in enumerate(frames, 1):
                        pre, post = seg(fr)
                        il_seg = ((pre - post) - d0) / 2.0  # 段差法同样是双程，除 2 得单程 IL
                        vals_seg.append(il_seg)
                        w.writerow([dt.datetime.now().strftime("%Y-%m-%d %H:%M:%S.%f")[:-3],
                                    direction, sp, i, f"{il_seg:.4f}", f"{pre:.4f}", f"{post:.4f}",
                                    f"{fr['il_vendor']:.4f}", f"{fr['rl']:.4f}", fr["avg"]])
                    f.flush()
                    mean_seg = statistics.fmean(vals_seg)
                    std_seg = statistics.pstdev(vals_seg) if len(vals_seg) > 1 else 0.0
                    summary.append({"方向": direction, "设定dB": sp,
                                    "IL_seg_dB": round(mean_seg, 4),
                                    "标准差dB": round(std_seg, 4),
                                    "IL_vendor_dB": round(statistics.fmean(fr["il_vendor"] for fr in frames), 4),
                                    "RL_dB": round(statistics.fmean(fr["rl"] for fr in frames), 4)})
                    print(f"  {direction:4s} {sp:5g} dB -> 段差 {mean_seg:.4f} dB "
                          f"(厂商 {summary[-1]['IL_vendor_dB']:.4f}) σ={std_seg:.4f}")

        with open(summary_path, "w", newline="", encoding="utf-8-sig") as f:
            w = csv.DictWriter(f, fieldnames=["方向", "设定dB", "IL_seg_dB", "标准差dB",
                                              "IL_vendor_dB", "RL_dB"])
            w.writeheader()
            w.writerows(summary)
        print(f"\n原始数据: {raw_path}\n汇总: {summary_path}")
    finally:
        voa.set_attenuation(20)
        voa.close()
        ofdr.close()


if __name__ == "__main__":
    main()
