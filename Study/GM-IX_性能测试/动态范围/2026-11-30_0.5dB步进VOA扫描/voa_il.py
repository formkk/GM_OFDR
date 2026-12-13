"""可编程衰减器（mVOA-C1）插损自动化测试。

光路：光源 -> MAP-300 mVOA-C1(TCP 8202) -> MAP-300 mOPM(TCP 8203)

用法：
  1) 采参考（方式 A：拆下 DUT，光源直连光功率计）
       python voa_il.py ref --ref-mode bypass --opm 8203 --wl 1310
     方式 B：不拆纤，VOA 置 0 dB 作参考
       python voa_il.py ref --ref-mode 0db --opm 8203 --wl 1310
  2) 正反向扫描（正向 1,2,5,10,20；反向 20,10,5,2,1，单遍）
       python voa_il.py sweep --opm 8203 --wl 1310 --points 1,2,5,10,20 --samples 10

输出（每次运行新建时间戳子目录）：
  out/<YYYYmmdd_HHMMSS>/voa_il_raw.csv       每帧原始功率（含 dBm 与 mW）
  out/<YYYYmmdd_HHMMSS>/voa_il_summary.csv   10 帧平均电平（mW/dBm）、衰减误差、迟滞、PASS/FAIL

指标：
  相对衰减 Δ = P(0) - P
  衰减误差  = Δ - 设定值
"""
import argparse
import csv
import datetime as dt
import json
import os
import statistics
import sys
import time

from map300 import Opm, Voa

REF_FILE = "reference.json"


# ---------- 参考值 ----------
def ref_key(opm_port, wl):
    return f"{opm_port}/{wl:.0f}"


def load_refs():
    if not os.path.exists(REF_FILE):
        return {}
    with open(REF_FILE, "r", encoding="utf-8") as f:
        return json.load(f)


def save_refs(refs):
    with open(REF_FILE, "w", encoding="utf-8") as f:
        json.dump(refs, f, ensure_ascii=False, indent=2)


# ---------- 仪器 ----------
def open_opm(args):
    opm = Opm(args.host, args.opm)
    opm.set_unit_dbm(args.ch)
    opm.set_wavelength(args.wl, args.ch)
    opm.set_averaging(args.avg, args.ch)
    opm.set_auto_range(True, args.ch)
    opm.io.drain_errors()
    print(f"OPM : {opm.idn}  端口 {args.opm} 通道 {args.ch} "
          f"波长 {opm.get_wavelength(args.ch):.0f} nm 平均 {opm.get_averaging(args.ch):.3f} s")
    return opm


def open_voa(args):
    voa = Voa(args.host, args.voa, args.dev)
    print(f"VOA : {voa.idn}  端口 {args.voa} 器件 {args.dev} "
          f"当前衰减 {voa.get_attenuation():.3f} dB")
    return voa


def measure(opm, voa, args, attenuation):
    """设置衰减 -> 稳定 -> 采样，返回 (均值, 标准差, 回读衰减, 各帧(时间,值))。"""
    actual = voa.set_attenuation_verified(attenuation, settle=0.0)
    time.sleep(args.settle)
    frames = opm.read_frames(args.ch, args.samples, args.interval)
    values = [v for _, v in frames]
    power = statistics.fmean(values)
    std = statistics.pstdev(values) if len(values) > 1 else 0.0
    if power > args.max_power:
        voa.set_attenuation(20)
        raise RuntimeError(f"功率 {power:.2f} dBm 超过保护门限 {args.max_power} dBm，已把 VOA 置 20 dB")
    return power, std, actual, frames


# ---------- 模式 ----------
def cmd_ref(args):
    opm = open_opm(args)
    if args.ref_mode == "bypass":
        input("请拆下 DUT、将光源直连光功率计，然后按回车采参考...")
        voa = None
    else:
        voa = open_voa(args)
        voa.set_attenuation_verified(0, settle=args.settle)
    power, std, _ = opm.read_avg(args.ch, args.samples, args.interval)
    if voa:
        voa.set_attenuation(20)
        voa.close()
    refs = load_refs()
    refs[ref_key(args.opm, args.wl)] = {
        "power_dbm": power,
        "std_db": std,
        "mode": args.ref_mode,
        "opm_port": args.opm,
        "channel": args.ch,
        "wavelength_nm": args.wl,
        "time": dt.datetime.now().isoformat(timespec="seconds"),
    }
    save_refs(refs)
    print(f"参考已保存: {power:.3f} dBm (σ={std:.3f} dB, 方式 {args.ref_mode})")
    opm.close()


def run_one_measurement(opm, voa, args, out, direction, setpoint):
    """测量一个设定点，逐帧写入原始值，返回 (相对衰减, 误差, 平均功率)。"""
    power, std, actual, frames = measure(opm, voa, args, setpoint)
    delta = args.ref_power - power if args.ref_mode == "0db" else args.p0 - power
    err = delta - setpoint
    for i, (ts, v) in enumerate(frames, 1):
        out.writerow([ts.strftime("%Y-%m-%d %H:%M:%S.%f")[:-3],
                      direction, setpoint, f"{actual:.3f}", i,
                      f"{v:.3f}", f"{10 ** (v / 10):.6f}"])
    return delta, err, power


def summarize(rows, args):
    """rows: list of (direction, setpoint, delta, err, power_dbm)"""
    groups = {}
    for direction, sp, delta, err, power in rows:
        groups.setdefault((direction, sp), []).append((delta, power))

    summary = []
    all_pass = True
    for sp in args.point_list:
        for direction in ("UP", "DOWN"):
            data = groups.get((direction, sp))
            if not data:
                continue
            mean = statistics.fmean(d for d, _ in data)
            power = statistics.fmean(p for _, p in data)
            tol = args.tol20 if sp >= 20 else args.tol
            all_pass &= abs(mean - sp) <= tol
            summary.append({"方向": direction, "设定dB": sp,
                            "平均功率mW": round(10 ** (power / 10), 6),
                            "平均功率dBm": round(power, 3),
                            "相对衰减dB": round(mean, 3),
                            "衰减误差dB": round(mean - sp, 3),
                            "IL(OPM)dB": round(args.ref_power - power, 3)})
    return summary, all_pass


def cmd_sweep(args):
    ref = load_refs().get(ref_key(args.opm, args.wl))
    if not ref:
        sys.exit(f"缺少 {ref_key(args.opm, args.wl)} 的参考值，请先执行 ref 模式。")
    if abs(ref["wavelength_nm"] - args.wl) > 0.5:
        sys.exit(f"参考波长 {ref['wavelength_nm']} nm 与当前 {args.wl} nm 不一致，请重采参考。")

    args.ref_power = ref["power_dbm"]
    args.point_list = sorted(float(x) for x in args.points.split(",") if x.strip())
    up_seq = args.point_list
    down_seq = list(reversed(up_seq))

    opm = open_opm(args)
    voa = open_voa(args)
    print(f"参考: {args.ref_power:.3f} dBm (方式 {ref['mode']})")
    print(f"正向: {' → '.join(f'{x:g}' for x in up_seq)} dB")
    print(f"反向: {' → '.join(f'{x:g}' for x in down_seq)} dB")

    stamp = dt.datetime.now().strftime("%Y%m%d_%H%M%S")
    out_dir = os.path.join("out", stamp)
    os.makedirs(out_dir, exist_ok=True)
    raw_path = os.path.join(out_dir, "voa_il_raw.csv")
    summary_path = os.path.join(out_dir, "voa_il_summary.csv")
    rows = []
    try:
        voa.set_attenuation_verified(20)  # 先保护
        base, base_std, _, _ = measure(opm, voa, args, 0)
        args.p0 = base
        print(f"0 dB 基准: {base:.3f} dBm (σ={base_std:.3f})")

        with open(raw_path, "w", newline="", encoding="utf-8-sig") as f:
            out = csv.writer(f)
            out.writerow(["时间", "方向", "设定衰减dB", "回读衰减dB", "帧号", "功率dBm", "功率mW"])
            for direction, seq in (("UP", up_seq), ("DOWN", down_seq)):
                for sp in seq:
                    delta, err, power = run_one_measurement(opm, voa, args, out, direction, sp)
                    rows.append((direction, sp, delta, err, power))
                    f.flush()
                    print(f"  {direction:4s} {sp:5g} dB -> 功率 {power:+.3f} dBm, 误差 {err:+.3f} dB")

        summary, all_pass = summarize(rows, args)
        with open(summary_path, "w", newline="", encoding="utf-8-sig") as f:
            w = csv.DictWriter(f, fieldnames=["方向", "设定dB", "平均功率mW", "平均功率dBm",
                                              "相对衰减dB", "衰减误差dB", "IL(OPM)dB"])
            w.writeheader()
            w.writerows(summary)

        print("\n方向  设定dB     平均mW   平均dBm    相对衰减     误差   IL(OPM)")
        for s in summary:
            rel, err = s["相对衰减dB"], s["衰减误差dB"]
            rel_s = f"{rel:.3f}" if isinstance(rel, float) else "   -   "
            err_s = f"{err:+.3f}" if isinstance(err, float) else "   -   "
            pmw = s["平均功率mW"]
            pmw_s = f"{pmw:.6f}" if isinstance(pmw, float) else "   -   "
            pdb = s["平均功率dBm"]
            pdb_s = f"{pdb:.3f}" if isinstance(pdb, float) else "  -  "
            il = s["IL(OPM)dB"]
            il_s = f"{il:.3f}" if isinstance(il, float) else "  -   "
            print(f"{s['方向']:4s} {s['设定dB']:>5g}  {pmw_s:>10}  {pdb_s:>7}  {rel_s:>8}  {err_s:>8}  {il_s:>7}")
        print(f"\n原始数据: {raw_path}\n汇总: {summary_path}\n总体: {'PASS' if all_pass else 'FAIL'}")
    finally:
        voa.set_attenuation(20)
        voa.close()
        opm.close()


def main():
    p = argparse.ArgumentParser(description="mVOA-C1 插损自动化测试")
    p.add_argument("mode", choices=["ref", "sweep"])
    p.add_argument("--host", default="192.168.5.5")
    p.add_argument("--voa", type=int, default=8202, help="VOA 模块端口")
    p.add_argument("--dev", type=int, default=2, help="VOA 器件号")
    p.add_argument("--opm", type=int, default=8203, help="光功率计端口")
    p.add_argument("--ch", type=int, default=1, help="光功率计通道")
    p.add_argument("--wl", type=float, default=1310.0, help="测试波长 nm")
    p.add_argument("--avg", type=float, default=0.1, help="功率计平均时间 s")
    p.add_argument("--samples", type=int, default=10, help="单点采样数")
    p.add_argument("--interval", type=float, default=0.05, help="采样间隔 s")
    p.add_argument("--settle", type=float, default=1.0, help="衰减切换后稳定等待 s")
    p.add_argument("--points", default="1,2,5,10,20", help="衰减设定点 dB")
    p.add_argument("--ref-mode", choices=["bypass", "0db"], default="bypass")
    p.add_argument("--max-power", type=float, default=10.5, help="功率保护门限 dBm")
    p.add_argument("--tol", type=float, default=0.2, help="常规衰减误差门限 dB")
    p.add_argument("--tol20", type=float, default=0.5, help="20 dB 及以上误差门限 dB")
    args = p.parse_args()

    if args.mode == "ref":
        cmd_ref(args)
    else:
        cmd_sweep(args)


if __name__ == "__main__":
    main()
