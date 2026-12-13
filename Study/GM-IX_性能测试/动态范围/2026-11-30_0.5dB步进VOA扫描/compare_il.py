"""对比光功率计与 OFDR 计算的 IL。

用法：python compare_il.py <opm_summary.csv> <ofdr_summary.csv>
输出：与 ofdr_summary 同目录的 il_compare.csv
"""
import csv
import os
import sys


def load(path, col):
    out = {}
    with open(path, encoding="utf-8-sig") as f:
        for row in csv.DictReader(f):
            key = (row["方向"], float(row["设定dB"]))
            out[key] = float(row[col])
    return out


def main():
    if len(sys.argv) != 3:
        sys.exit("用法: python compare_il.py <opm_summary.csv> <ofdr_summary.csv>")
    opm_path, ofdr_path = sys.argv[1], sys.argv[2]
    opm = load(opm_path, "IL(OPM)dB")
    ofdr = load(ofdr_path, "IL_seg_dB")

    rows = []
    for key in sorted(opm, key=lambda k: (k[0] != "UP", k[1])):
        if key not in ofdr:
            continue
        deviation = ofdr[key] - opm[key]
        rows.append({"方向": key[0], "设定dB": key[1],
                     "IL_OPM_dB": round(opm[key], 3),
                     "IL_OFDR_dB": round(ofdr[key], 3),
                     "偏差_dB": round(deviation, 3)})

    out_path = os.path.join(os.path.dirname(ofdr_path) or ".", "il_compare.csv")
    with open(out_path, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, fieldnames=["方向", "设定dB", "IL_OPM_dB", "IL_OFDR_dB", "偏差_dB"])
        w.writeheader()
        w.writerows(rows)

    devs = [r["偏差_dB"] for r in rows]
    print(f"{'方向':<5}{'设定':>5}{'IL_OPM':>9}{'IL_OFDR':>9}{'偏差':>8}")
    for r in rows:
        print(f"{r['方向']:<5}{r['设定dB']:>5g}{r['IL_OPM_dB']:>9.3f}"
              f"{r['IL_OFDR_dB']:>9.3f}{r['偏差_dB']:>+8.3f}")
    print(f"\n平均偏差 {sum(devs)/len(devs):+.3f} dB  "
          f"最大绝对偏差 {max(abs(d) for d in devs):.3f} dB")
    print(f"输出: {out_path}")


if __name__ == "__main__":
    main()
