"""批量插损(IL)测试脚本 —— 基于 MAP-300 mOPM 光功率计。

用法（在 c:\\Mycode\\OPM_test 下）：
  1) 采参考：把“光源 -> 光功率计”直连（跳过 DUT），执行
       python il_test.py ref --opm 8208 --wl 1550 --ch 1
  2) 实时监视功率（找光/对光时用）：
       python il_test.py monitor --opm 8208 --wl 1550 --ch 1
  3) 批量测 DUT：DUT 列表 CSV 每行 "编号,通道,备注"（通道可省略，默认 1）
       python il_test.py run duts.csv --opm 8208 --wl 1550
     默认每个 DUT 前暂停等待接线并回车；加 --delay 3 则自动等待 3 秒后测量。

IL = 参考功率(dBm) - DUT 功率(dBm)，结果实时追加写入 il_results_<时间>.csv
"""
import argparse
import csv
import datetime as dt
import json
import os
import sys
import time

from map300 import Opm

REF_FILE = "reference.json"


def load_refs():
    if not os.path.exists(REF_FILE):
        return {}
    with open(REF_FILE, "r", encoding="utf-8") as f:
        return json.load(f)


def save_refs(refs):
    with open(REF_FILE, "w", encoding="utf-8") as f:
        json.dump(refs, f, ensure_ascii=False, indent=2)


def open_opm(args):
    opm = Opm(args.host, args.opm, timeout=3.0)
    opm.set_unit_dbm(args.ch)
    opm.set_wavelength(args.wl, args.ch)
    if args.avg:
        opm.set_averaging(args.avg, args.ch)
    opm.set_auto_range(True, args.ch)
    print(f"已连接: {opm.idn}  (端口 {args.opm}, 通道 {args.ch}, "
          f"波长 {opm.get_wavelength(args.ch):.0f} nm, "
          f"平均 {opm.get_averaging(args.ch):.3f} s, 通道数 {opm.channel_count})")
    return opm


def cmd_ref(args):
    opm = open_opm(args)
    input("请先把光源直接接到光功率计（不接 DUT），然后按回车采参考...")
    mean, std, _ = opm.read_avg(args.ch, args.samples, args.interval)
    refs = load_refs()
    refs.setdefault(str(args.opm), {})[str(args.ch)] = {
        "power_dbm": mean,
        "std_db": std,
        "wavelength_nm": args.wl,
        "time": dt.datetime.now().isoformat(timespec="seconds"),
    }
    save_refs(refs)
    print(f"参考已保存: {mean:.3f} dBm (σ={std:.3f} dB)")
    opm.close()


def cmd_monitor(args):
    opm = open_opm(args)
    print("实时功率 (Ctrl+C 退出):")
    try:
        while True:
            print(f"{dt.datetime.now().strftime('%H:%M:%S')}  {opm.read(args.ch):+.3f} dBm")
            time.sleep(args.interval or 0.5)
    except KeyboardInterrupt:
        pass
    finally:
        opm.close()


def cmd_run(args):
    ref = load_refs().get(str(args.opm), {}).get(str(args.ch))
    if not ref:
        sys.exit(f"没有端口 {args.opm} 通道 {args.ch} 的参考值，请先执行 ref 模式。")
    if abs(ref["wavelength_nm"] - args.wl) > 0.5:
        print(f"警告: 参考波长 {ref['wavelength_nm']} nm 与当前 {args.wl} nm 不一致")

    with open(args.csv, newline="", encoding="utf-8-sig") as f:
        duts = [row for row in csv.reader(f) if row and row[0].strip()]
    if duts and duts[0][0].strip() in ("编号", "id", "ID"):
        duts = duts[1:]

    opm = open_opm(args)
    out_path = f"il_results_{dt.datetime.now():%Y%m%d_%H%M%S}.csv"
    with open(out_path, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["时间", "编号", "通道", "波长nm", "功率dBm", "标准差dB", "插损dB", "备注"])
        print(f"参考 {ref['power_dbm']:.3f} dBm，共 {len(duts)} 个 DUT，结果写入 {out_path}")
        for i, row in enumerate(duts, 1):
            dut_id = row[0].strip()
            ch = int(row[1]) if len(row) > 1 and row[1].strip() else args.ch
            note = row[2] if len(row) > 2 else ""
            if args.delay is None:
                input(f"[{i}/{len(duts)}] 接好 DUT {dut_id} 后按回车测量...")
            else:
                print(f"[{i}/{len(duts)}] {args.delay}s 后测量 DUT {dut_id} ...")
                time.sleep(args.delay)
            mean, std, _ = opm.read_avg(ch, args.samples, args.interval)
            il = ref["power_dbm"] - mean
            w.writerow([dt.datetime.now().strftime("%Y-%m-%d %H:%M:%S"), dut_id, ch,
                        args.wl, f"{mean:.3f}", f"{std:.3f}", f"{il:.3f}", note])
            f.flush()
            print(f"    {mean:+.3f} dBm  ->  IL = {il:.3f} dB  (σ={std:.3f})")
    opm.close()
    print("完成。")


def main():
    p = argparse.ArgumentParser(description="MAP-300 mOPM 批量 IL 测试")
    p.add_argument("mode", choices=["ref", "monitor", "run"])
    p.add_argument("csv", nargs="?", help="run 模式的 DUT 列表 CSV")
    p.add_argument("--host", default="192.168.5.5")
    p.add_argument("--opm", type=int, default=8208, help="mOPM 模块 socket 端口")
    p.add_argument("--ch", type=int, default=1, help="光功率计通道")
    p.add_argument("--wl", type=float, default=1550.0, help="测试波长 nm")
    p.add_argument("--avg", type=float, default=0.1, help="功率计平均时间 s")
    p.add_argument("--samples", type=int, default=5, help="每次测量的采样点数")
    p.add_argument("--interval", type=float, default=0.1, help="采样间隔 s")
    p.add_argument("--delay", type=float, default=None, help="DUT 间隔自动等待秒数（不设则按回车）")
    args = p.parse_args()

    if args.mode == "ref":
        cmd_ref(args)
    elif args.mode == "monitor":
        cmd_monitor(args)
    else:
        if not args.csv:
            sys.exit("run 模式需要提供 DUT 列表 CSV")
        cmd_run(args)


if __name__ == "__main__":
    main()
