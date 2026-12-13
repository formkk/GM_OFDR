using System;
using System.Collections.Generic;
using System.Globalization;
using GmixLx.Core;

namespace GmixLx.Tests
{
    /// <summary>
    /// 与参考 demo（research/demo-lga50/DataReceiver.cs）的 8 峰判定对齐检查：
    /// 绝对阈值 −77.5、合并 50 行、半窗 250 行、恰好 8 峰；电平偏移只平移 RL、不改变 IL。
    /// </summary>
    static class DemoParityTests
    {
        public static void Run(ref int failures)
        {
            RunDefaults(ref failures);
            RunEightPeaks(ref failures);
            RunOffsetInvariance(ref failures);
            RunMergeGap(ref failures);
            Console.WriteLine("PASS 8 峰判定：demo 对齐（阈值/行数/偏移/合并间隔）");
        }

        static void RunDefaults(ref int failures)
        {
            var config = new CurveMetricsConfig();
            Check(ref failures, "demo 对齐：阈值 −77.5 dB", Math.Abs(config.PeakThresholdDb + 77.5) < 1e-12);
            Check(ref failures, "demo 对齐：合并间隔 50 行", config.PeakMergeGapRows == 50);
            Check(ref failures, "demo 对齐：局部平均半窗 250 行", config.AvgHalfWindowRows == 250);
            Check(ref failures, "demo 对齐：电平偏移默认 0", config.LevelOffsetDb == 0.0);
        }

        static void RunEightPeaks(ref int failures)
        {
            CurveMetricsConfig config = StandardConfig();
            double[] curve = EightPeakCurve();
            PathMetrics m = CurveMetrics.Compute(curve, 1, 1, config);
            Check(ref failures, "demo 对齐：8 峰曲线可计算", m.Succeeded, m.Failure);
            Check(ref failures, "demo 对齐：峰数恰为 8", m.PeakCount == 8);
        }

        static void RunOffsetInvariance(ref int failures)
        {
            CurveMetricsConfig config = StandardConfig();
            double[] curve = EightPeakCurve();

            double offset = 20.0;
            var shifted = new double[curve.Length];
            for (int i = 0; i < curve.Length; i++) shifted[i] = curve[i] + offset;

            PathMetrics raw = CurveMetrics.Compute(curve, 1, 1, config);
            PathMetrics moved = CurveMetrics.Compute(shifted, 1, 1, config);

            Check(ref failures, "demo 对齐：偏移后仍可计算", raw.Succeeded && moved.Succeeded);
            Check(ref failures, "demo 对齐：偏移不改变 IL-DUT",
                Near(raw.IlDut, moved.IlDut, 1e-9));
            Check(ref failures, "demo 对齐：偏移不改变 IL-IN", Near(raw.IlIn, moved.IlIn, 1e-9));
            Check(ref failures, "demo 对齐：偏移不改变 IL-OUT", Near(raw.IlOut, moved.IlOut, 1e-9));
            Check(ref failures, "demo 对齐：偏移恰好平移 RL-DUT 一次",
                Near(raw.RlDut + offset, moved.RlDut, 1e-9),
                raw.RlDut.ToString("F6", CultureInfo.InvariantCulture) + " → "
                + moved.RlDut.ToString("F6", CultureInfo.InvariantCulture));
        }

        static void RunMergeGap(ref int failures)
        {
            CurveMetricsConfig config = StandardConfig();

            // 两个单行过阈段，间隔 50 行未过阈 → 合并为一个峰
            List<CurvePeak> merged = CurveMetrics.FindPeaks(
                TwoSegments(50), config.PeakThresholdDb, config.PeakMergeGapRows);
            Check(ref failures, "demo 对齐：间隔 50 行合并为一个峰", merged.Count == 1,
                "实际 " + merged.Count);

            // 间隔 51 行 → 两个独立峰
            List<CurvePeak> split = CurveMetrics.FindPeaks(
                TwoSegments(51), config.PeakThresholdDb, config.PeakMergeGapRows);
            Check(ref failures, "demo 对齐：间隔 51 行拆为两个峰", split.Count == 2,
                "实际 " + split.Count);
        }

        static CurveMetricsConfig StandardConfig()
        {
            return new CurveMetricsConfig
            {
                MetersPerRow = 0.0002,
                MarkAM = 0.3,      // 1500 行
                MarkDM = 1.5       // 7500 行
            };
        }

        static double[] EightPeakCurve()
        {
            var levels = new double[12000];
            for (int i = 0; i < levels.Length; i++) levels[i] = -110.0;
            int[] rows = { 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000 };
            foreach (int r in rows)
            {
                for (int k = -2; k <= 2; k++)
                {
                    int idx = r + k;
                    if (idx >= 0 && idx < levels.Length) levels[idx] = -50.0 - Math.Abs(k);
                }
            }
            return levels;
        }

        static double[] TwoSegments(int gapRows)
        {
            int first = 100;
            int second = first + 1 + gapRows;
            var levels = new double[second + 10];
            for (int i = 0; i < levels.Length; i++) levels[i] = -110.0;
            levels[first] = -60.0;
            levels[second] = -60.0;
            return levels;
        }

        static bool Near(double a, double b, double tol)
        {
            return Math.Abs(a - b) <= tol;
        }

        static void Check(ref int failures, string name, bool ok, string detail = null)
        {
            if (ok)
            {
                Console.WriteLine("PASS " + name);
                return;
            }
            failures++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
        }
    }
}
