using System;
using System.Globalization;
using GmixLx.Core;

namespace GmixLx.Tests
{
    /// <summary>
    /// 行数参数对比用例：demo 行数（合并 50 / 半窗 250）与按物理长度归一后的行数
    /// （合并 23 / 半窗 117，对应 10 mm / 50 mm @ 映讯步距 0.425836 mm）在同一曲线的结果并排打印。
    /// 只读对比，不改变产品默认值；用于判断"沿用 demo 行数"与"按物理长度归一"差多少。
    /// </summary>
    internal static class MetricWindowCompareTests
    {
        /// <summary>映讯原生步距（m/行）。</summary>
        const double PitchM = 0.0004258363425773126;

        // demo 随包口径：0.2 mm/行；合并 50 行 = 10 mm，半窗 250 行 = 50 mm
        const int DemoMergeRows = 50;
        const int DemoHalfRows = 250;
        const double DemoMergeM = 50 * 0.0002;
        const double DemoHalfM = 250 * 0.0002;

        const double BackgroundDb = -110.0;
        const double PeakDb = -70.0;
        const int RowCount = 20000;

        public static void Run(ref int failures)
        {
            int mergeNorm = (int)Math.Round(DemoMergeM / PitchM);
            int halfNorm = (int)Math.Round(DemoHalfM / PitchM);

            Console.WriteLine("---- 行数参数对比（步距 " + Mm(PitchM) + " mm/行）----");
            Console.WriteLine("  合并间距：demo " + DemoMergeRows + " 行 = " + Mm(DemoMergeRows * PitchM)
                + " mm  |  归一 " + mergeNorm + " 行 = " + Mm(mergeNorm * PitchM) + " mm");
            Console.WriteLine("  局部半窗：demo " + DemoHalfRows + " 行 = ±" + Mm(DemoHalfRows * PitchM)
                + " mm  |  归一 " + halfNorm + " 行 = ±" + Mm(halfNorm * PitchM) + " mm");

            RunWideValley(ref failures, mergeNorm, halfNorm);
            RunWindowTouchesPeak(ref failures, mergeNorm, halfNorm);
            RunSplitAmbiguity(ref failures, mergeNorm);

            Console.WriteLine("PASS 行数参数对比（宽谷等价 / 半窗触峰 / 30 行间隔歧义）");
        }

        /// <summary>场景 1：所有采样点离最近峰都超过 106 mm，两套半窗读到的都是同一段背散射底，结果应完全一致。</summary>
        static void RunWideValley(ref int failures, int mergeNorm, int halfNorm)
        {
            double[] curve = BuildCurve(new double[] { 700, 1400, 2100, 4200, 5600, 7600, 9200, 11200 });
            PathMetrics demo = CurveMetrics.Compute(curve, 1, 1, Config(DemoMergeRows, DemoHalfRows, 3522, 10500));
            PathMetrics norm = CurveMetrics.Compute(curve, 1, 1, Config(mergeNorm, halfNorm, 3522, 10500));

            Console.WriteLine("-- 场景 1：宽谷（采样点距最近峰 > 106 mm）--");
            PrintRow(DemoMergeRows + "/" + DemoHalfRows, demo);
            PrintRow(mergeNorm + "/" + halfNorm, norm);
            Console.WriteLine("  IL-DUT 差值 = " + F3(norm.IlDut - demo.IlDut) + " dB");

            Check(ref failures, "对比：宽谷下两套参数均为 8 峰", demo.PeakCount == 8 && norm.PeakCount == 8,
                "demo " + demo.PeakCount + " / norm " + norm.PeakCount);
            Check(ref failures, "对比：宽谷下两套参数均计算成功", demo.Succeeded && norm.Succeeded,
                demo.Failure + " | " + norm.Failure);
            Check(ref failures, "对比：宽谷下半窗宽度不改变 IL-DUT",
                Math.Abs(norm.IlDut - demo.IlDut) < 1e-9,
                F3(norm.IlDut) + " vs " + F3(demo.IlDut));
            Check(ref failures, "对比：宽谷下 RL 三项完全一致",
                Math.Abs(norm.RlDut - demo.RlDut) < 1e-9
                && Math.Abs(norm.RlIn - demo.RlIn) < 1e-9
                && Math.Abs(norm.RlOut - demo.RlOut) < 1e-9);
        }

        /// <summary>场景 2：把一个峰放到 A 点前方 188 行（80 mm）。250 行半窗会吃到它，117 行不会。</summary>
        static void RunWindowTouchesPeak(ref int failures, int mergeNorm, int halfNorm)
        {
            double[] curve = BuildCurve(new double[] { 700, 1400, 3334, 4200, 5600, 7600, 9200, 11200 });
            PathMetrics demo = CurveMetrics.Compute(curve, 1, 1, Config(DemoMergeRows, DemoHalfRows, 3522, 10500));
            PathMetrics norm = CurveMetrics.Compute(curve, 1, 1, Config(mergeNorm, halfNorm, 3522, 10500));

            Console.WriteLine("-- 场景 2：峰距 A 点 188 行（" + Mm(188 * PitchM) + " mm），仅 250 行半窗会覆盖 --");
            PrintRow(DemoMergeRows + "/" + DemoHalfRows, demo);
            PrintRow(mergeNorm + "/" + halfNorm, norm);
            Console.WriteLine("  IL-DUT 差值 = " + F3(norm.IlDut - demo.IlDut) + " dB");

            Check(ref failures, "对比：半窗触峰时两套参数仍各为 8 峰", demo.PeakCount == 8 && norm.PeakCount == 8,
                "demo " + demo.PeakCount + " / norm " + norm.PeakCount);
            Check(ref failures, "对比：250 行半窗吃到峰后 IL-DUT 明显变大",
                demo.IlDut - norm.IlDut > 1.0,
                "demo " + F3(demo.IlDut) + " vs norm " + F3(norm.IlDut));
            Check(ref failures, "对比：半窗触峰不改变 RL",
                Math.Abs(norm.RlDut - demo.RlDut) < 1e-9,
                F3(norm.RlDut) + " vs " + F3(demo.RlDut));
        }

        /// <summary>
        /// 场景 3：一段 30 行（12.8 mm）的间隔。50 行合并成一个峰，23 行拆成两个峰。
        /// 同一组数据无法同时满足"反射内凹陷要合并"和"两个真反射不能合并"。
        /// </summary>
        static void RunSplitAmbiguity(ref int failures, int mergeNorm)
        {
            double[] curve = BuildCurve(new double[] { 700, 1400, 2100, 4200, 4241, 5600, 7600, 9200, 11200 });
            PathMetrics demo = CurveMetrics.Compute(curve, 1, 1, Config(DemoMergeRows, DemoHalfRows, 3522, 10500));
            PathMetrics norm = CurveMetrics.Compute(curve, 1, 1, Config(mergeNorm, DemoHalfRows, 3522, 10500));

            Console.WriteLine("-- 场景 3：间隔 30 行（" + Mm(30 * PitchM) + " mm），两侧各一个 11 行峰 --");
            PrintRow(DemoMergeRows + "/" + DemoHalfRows, demo);
            PrintRow(mergeNorm + "/" + DemoHalfRows, norm);
            Console.WriteLine("  若这是同一反射的内部凹陷：23 行会拆成 9 峰 → 整帧作废");
            Console.WriteLine("  若这是两个真实反射：50 行会并成 7 峰 → 整帧作废");

            Check(ref failures, "对比：30 行间隔在 50 行参数下合并为 8 峰", demo.PeakCount == 8 && demo.Succeeded,
                "实际 " + demo.PeakCount + " " + demo.Failure);
            Check(ref failures, "对比：30 行间隔在 23 行参数下拆成 9 峰", norm.PeakCount == 9 && !norm.Succeeded,
                "实际 " + norm.PeakCount + " " + norm.Failure);
        }

        static CurveMetricsConfig Config(int mergeRows, int halfRows, double markARow, double markDRow)
        {
            return new CurveMetricsConfig
            {
                PeakThresholdDb = -77.5,
                PeakMergeGapRows = mergeRows,
                AvgHalfWindowRows = halfRows,
                MetersPerRow = PitchM,
                MarkAM = markARow * PitchM,
                MarkDM = markDRow * PitchM
            };
        }

        /// <summary>合成曲线：背景 −110 dBm，给定行号处放置 11 行宽、峰顶 −70 dBm 的峰。</summary>
        static double[] BuildCurve(double[] peakRows)
        {
            var levels = new double[RowCount];
            for (int i = 0; i < levels.Length; i++) levels[i] = BackgroundDb;
            foreach (double row in peakRows) AddPeak(levels, (int)Math.Round(row));
            return levels;
        }

        static void AddPeak(double[] levels, int center)
        {
            for (int k = -5; k <= 5; k++)
            {
                int idx = center + k;
                if (idx < 0 || idx >= levels.Length) continue;
                double value = PeakDb - Math.Abs(k);
                if (value > levels[idx]) levels[idx] = value;
            }
        }

        static void PrintRow(string label, PathMetrics m)
        {
            if (!m.Succeeded)
            {
                Console.WriteLine("  " + Pad(label, 9) + "峰数 " + Pad(m.PeakCount.ToString(), 3) + m.Failure);
                return;
            }
            Console.WriteLine("  " + Pad(label, 9)
                + "峰数 " + Pad(m.PeakCount.ToString(), 4)
                + "IL-DUT " + Pad(F3(m.IlDut), 9)
                + "IL-IN " + Pad(F3(m.IlIn), 9)
                + "IL-OUT " + Pad(F3(m.IlOut), 9)
                + "RL-DUT " + Pad(F3(m.RlDut), 9)
                + "RL-IN " + Pad(F3(m.RlIn), 9)
                + "RL-OUT " + Pad(F3(m.RlOut), 9)
                + "链路 " + Pad(F4(m.LinkLengthM), 8) + " m"
                + "  DUT " + Pad(F4(m.DutPathM), 8) + " m");
        }

        static string F3(double value)
        {
            return value.ToString("F3", CultureInfo.InvariantCulture);
        }

        static string F4(double value)
        {
            return value.ToString("F4", CultureInfo.InvariantCulture);
        }

        static string Mm(double meters)
        {
            return (meters * 1000.0).ToString("F2", CultureInfo.InvariantCulture);
        }

        static string Pad(string text, int width)
        {
            return text.Length >= width ? text : text + new string(' ', width - text.Length);
        }

        static void Check(ref int failures, string name, bool ok, string detail = null)
        {
            if (ok) return;
            failures++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
        }
    }
}
