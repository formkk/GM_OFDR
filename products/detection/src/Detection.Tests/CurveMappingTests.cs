using System;
using Detection.Core;

namespace Detection.Tests
{
    /// <summary>
    /// C2 单元测试：距离轴映射 + 64 路指标算法（完全对齐 demo 行为基线）。
    /// </summary>
    internal static class CurveMappingTests
    {
        static void Check(ref int failures, string name, bool ok)
        {
            if (!ok)
            {
                failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        static bool Near(double a, double b, double tol)
        {
            return Math.Abs(a - b) <= tol * Math.Max(1.0, Math.Abs(b));
        }

        static void ExpectThrow(ref int failures, string name, Action action)
        {
            try
            {
                action();
                failures++;
                Console.WriteLine("FAIL " + name + "（应抛异常但未抛）");
            }
            catch (ArgumentOutOfRangeException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine("FAIL " + name + "（异常 " + ex.GetType().Name + "）");
            }
        }

        /// <summary>构造 8 峰合成曲线：背景 −110 dB，峰顶 −50 dB，三角峰半宽 5 行。</summary>
        internal static double[] BuildEightPeakCurve(int length, int[] peakRows)
        {
            var levels = new double[length];
            for (int i = 0; i < length; i++) levels[i] = -110.0;
            foreach (int row in peakRows)
            {
                for (int k = -5; k <= 5; k++)
                {
                    int idx = row + k;
                    if (idx < 0 || idx >= length) continue;
                    double level = -50.0 - Math.Abs(k) * 2.0;
                    if (level > levels[idx]) levels[idx] = level;
                }
            }
            return levels;
        }

        public static void Run(ref int failures)
        {
            RunAxis(ref failures);
            RunPeaks(ref failures);
            RunMetrics(ref failures);
            RunPeakEventFilter(ref failures);
        }

        static void RunPeakEventFilter(ref int failures)
        {
            const double pitch = 0.000185;

            // 相距 6 mm、弱 28 dB：弱峰判旁瓣（商用规则：窗口内高出 8 dB 即为旁瓣）
            var side = new System.Collections.Generic.List<Lga50Peak>
            {
                new Lga50Peak { Centroid = 2.10263 / pitch, Db = -58.65 },
                new Lga50Peak { Centroid = 2.10874 / pitch, Db = -86.54 }
            };
            var sideEvents = PeakEventFilter.Apply(side, pitch, 0.010, 0.020, 8.0);
            Check(ref failures, "事件过滤：弱 28 dB 的紧邻峰判旁瓣",
                sideEvents.Count == 2
                && sideEvents[0].Status == PeakEventStatus.Ok
                && sideEvents[1].Status == PeakEventStatus.Sidelobe);

            // 相距 6 mm、幅差 2 dB：合并为一个（保留较强者并标 Merged）
            var close = new System.Collections.Generic.List<Lga50Peak>
            {
                new Lga50Peak { Centroid = 2.10000 / pitch, Db = -58.0 },
                new Lga50Peak { Centroid = 2.10600 / pitch, Db = -56.0 }
            };
            var closeEvents = PeakEventFilter.Apply(close, pitch, 0.010, 0.020, 8.0);
            Check(ref failures, "事件过滤：6 mm 内两峰合并为一个",
                closeEvents.Count == 1
                && closeEvents[0].Status == PeakEventStatus.Merged
                && Math.Abs(closeEvents[0].Peak.Db + 56.0) < 1e-9);

            // 相距 30 mm：两个独立事件
            var apart = new System.Collections.Generic.List<Lga50Peak>
            {
                new Lga50Peak { Centroid = 2.00 / pitch, Db = -58.0 },
                new Lga50Peak { Centroid = 2.03 / pitch, Db = -70.0 }
            };
            var apartEvents = PeakEventFilter.Apply(apart, pitch, 0.010, 0.020, 8.0);
            Check(ref failures, "事件过滤：30 mm 间距保留两个独立事件",
                apartEvents.Count == 2
                && apartEvents[0].Status == PeakEventStatus.Ok
                && apartEvents[1].Status == PeakEventStatus.Ok);
        }

        static void RunAxis(ref int failures)
        {
            Check(ref failures, "LGA50：默认点距 185 µm", Lga50CurveMapping.DefaultPitchM == 0.000185);

            double[] axis = Lga50CurveMapping.ToDistance(3, 0.000185, 0.0);
            Check(ref failures, "LGA50：距离轴长度与原点", axis.Length == 3 && axis[0] == 0.0);
            Check(ref failures, "LGA50：距离轴步进 = 点距",
                Near(axis[1], 0.000185, 1e-12) && Near(axis[2], 0.00037, 1e-12));

            double[] shifted = Lga50CurveMapping.ToDistance(2, 0.000185, 0.1);
            Check(ref failures, "LGA50：FIBER_START 作为轴原点",
                Near(shifted[0], 0.1, 1e-12) && Near(shifted[1], 0.100185, 1e-12));

            double[] full = Lga50CurveMapping.ToDistance(82152, 0.000185, 0.0);
            Check(ref failures, "LGA50：82152 点量程 ≈ 15.198 m",
                Near(full[full.Length - 1], 15.197935, 1e-9));

            ExpectThrow(ref failures, "LGA50：点距为 0 拒绝",
                () => Lga50CurveMapping.ToDistance(10, 0.0, 0.0));
            ExpectThrow(ref failures, "LGA50：点距为负拒绝",
                () => Lga50CurveMapping.ToDistance(10, -0.0001, 0.0));
            ExpectThrow(ref failures, "LGA50：点数为 0 拒绝",
                () => Lga50CurveMapping.ToDistance(0, 0.000185, 0.0));
        }

        static void RunPeaks(ref int failures)
        {
            // demo 阈值分段：背景低于阈值，每个峰一段；相邻段间隔 > mergeGap 视为独立峰
            double[] curve = BuildEightPeakCurve(12000, new int[] { 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000 });
            var peaks = Lga50Metrics.FindPeaks(curve, -77.5, 50);
            Check(ref failures, "LGA50：8 峰曲线检出 8 峰", peaks.Count == 8);
            Check(ref failures, "LGA50：峰顶位置正确",
                peaks.Count == 8 && peaks[0].Index == 1000 && peaks[7].Index == 8000);
            Check(ref failures, "LGA50：峰顶电平 −50 dB",
                peaks.Count == 8 && Near(peaks[0].Db, -50.0, 1e-9));
            Check(ref failures, "LGA50：质心落在峰顶附近",
                peaks.Count == 8 && Math.Abs(peaks[0].Centroid - 1000.0) < 0.5);
            Check(ref failures, "LGA50：峰宽 11 行", peaks.Count == 8 && peaks[0].Width == 11);

            // 相邻过阈段间隔 ≤ mergeGap 合并为一个峰
            var merged = new double[400];
            for (int i = 0; i < merged.Length; i++) merged[i] = -110.0;
            for (int i = 100; i <= 104; i++) merged[i] = -50.0;
            for (int i = 110; i <= 114; i++) merged[i] = -52.0;   // 间隔 5 行 < 50 → 合并
            var mergedPeaks = Lga50Metrics.FindPeaks(merged, -77.5, 50);
            Check(ref failures, "LGA50：间隔小于 mergeGap 的段合并为一峰", mergedPeaks.Count == 1);

            var separated = new double[400];
            for (int i = 0; i < separated.Length; i++) separated[i] = -110.0;
            for (int i = 100; i <= 104; i++) separated[i] = -50.0;
            for (int i = 200; i <= 204; i++) separated[i] = -50.0;  // 间隔 95 行 > 50 → 两峰
            var separatedPeaks = Lga50Metrics.FindPeaks(separated, -77.5, 50);
            Check(ref failures, "LGA50：间隔大于 mergeGap 视为两峰", separatedPeaks.Count == 2);

            var empty = Lga50Metrics.FindPeaks(new double[] { -120, -121 }, -77.5, 50);
            Check(ref failures, "LGA50：全低于阈值无峰", empty.Count == 0);
        }

        static void RunMetrics(ref int failures)
        {
            // 判据按 demo 固定行数：50 行合并、250 行半窗（与设备点距无关）
            var lga = new Lga50MetricsConfig { MetersPerRow = 0.000185, MarkAM = 4.44, MarkDM = 10.6005 };
            Check(ref failures, "LGA50：合并间隔固定 50 行", lga.PeakMergeGapRows == 50);
            Check(ref failures, "LGA50：局部平均半窗固定 250 行", lga.AvgHalfWindowRows == 250);
            Check(ref failures, "LGA50：阈值固定 −77.5 dB", Math.Abs(lga.PeakThresholdDb + 77.5) < 1e-12);
            Check(ref failures, "LGA50：4.44 m → 24000 行", lga.RowOfMeters(lga.MarkAM) == 24000);
            Check(ref failures, "LGA50：10.6005 m → 57300 行", lga.RowOfMeters(lga.MarkDM) == 57300);

            var config = new Lga50MetricsConfig
            {
                MetersPerRow = 0.0002,
                MarkAM = 0.3,              // 1500 行
                MarkDM = 1.5,              // 7500 行
                AvgHalfWindowRows = 100,
                PeakMergeGapRows = 50
            };

            double[] curve = BuildEightPeakCurve(12000, new int[] { 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000 });
            PathMetrics m = Lga50Metrics.Compute(curve, 1, 1, config);

            Check(ref failures, "LGA50：8 峰曲线指标计算成功", m.Succeeded);
            Check(ref failures, "LGA50：峰数记录为 8", m.PeakCount == 8);
            // 链路长度 = E(8000) × 0.0002 = 1.6 m；DUT 光程 = (C(7000) − B(4000)) × 0.0002 = 0.6 m
            Check(ref failures, "LGA50：链路长度 = E 行 × 系数", Near(m.LinkLengthM, 1.6, 1e-9));
            Check(ref failures, "LGA50：DUT 光程 = (C − B) 行 × 系数", Near(m.DutPathM, 0.6, 1e-9));

            // 合成曲线各段功率一致 → A/D/BB/CC 局部平均相同 → IL 三项均为 0
            Check(ref failures, "LGA50：等功率段 IL-DUT = 0",
                m.Succeeded && Math.Abs(m.IlDut) < 1e-9);
            Check(ref failures, "LGA50：等功率段 IL-IN = 0",
                m.Succeeded && Math.Abs(m.IlIn) < 1e-9);
            Check(ref failures, "LGA50：等功率段 IL-OUT = 0",
                m.Succeeded && Math.Abs(m.IlOut) < 1e-9);

            // 基准修正按通道叠加
            var calibrated = new Lga50MetricsConfig
            {
                MetersPerRow = 0.0002,
                MarkAM = 0.3,
                MarkDM = 1.5,
                AvgHalfWindowRows = 100,
                PeakMergeGapRows = 50,
                SroBase = 1.5,
                SriByIn = new double[] { 0.2, 0, 0, 0, 0, 0, 0, 0 },
                SroByOut = new double[] { 0.3, 0, 0, 0, 0, 0, 0, 0 },
                SrbByIn = new double[] { 0.4, 0, 0, 0, 0, 0, 0, 0 },
                SrcByOut = new double[] { 0.5, 0, 0, 0, 0, 0, 0, 0 }
            };
            PathMetrics c = Lga50Metrics.Compute(curve, 1, 1, calibrated);
            Check(ref failures, "LGA50：IL-DUT = 原始值 + SRO + SRI + SRO(out)",
                c.Succeeded && Near(c.IlDut, 2.0, 1e-9));
            Check(ref failures, "LGA50：IL-IN = 原始值 + SRB", c.Succeeded && Near(c.IlIn, 0.4, 1e-9));
            Check(ref failures, "LGA50：IL-OUT = 原始值 + SRC", c.Succeeded && Near(c.IlOut, 0.5, 1e-9));

            // 峰数不足 8 → 明确判不可计算（不兜底）
            double[] seven = BuildEightPeakCurve(12000,
                new int[] { 1000, 2000, 3000, 4000, 5000, 6000, 7000 });
            PathMetrics bad = Lga50Metrics.Compute(seven, 1, 1, config);
            Check(ref failures, "LGA50：7 峰判不可计算且不造假值",
                !bad.Succeeded && bad.PeakCount == 7
                && bad.Failure.Contains("7")
                && double.IsNaN(bad.IlDut));

            // 标记点越过曲线长度 → 明确失败
            var tooShort = new Lga50MetricsConfig { MarkAM = 0.3, MarkDM = 19.9998, AvgHalfWindowRows = 100 };
            PathMetrics oob = Lga50Metrics.Compute(curve, 1, 1, tooShort);
            Check(ref failures, "LGA50：标记点越界判失败", !oob.Succeeded);

            // 绝对阈值 −77.5：demo 原行为
            var absolute = new Lga50MetricsConfig();
            Check(ref failures, "LGA50：阈值固定 −77.5 dB",
                Math.Abs(absolute.PeakThresholdDb + 77.5) < 1e-12);
            Check(ref failures, "LGA50：噪声底取中位数",
                Near(Lga50Metrics.NoiseFloorMedian(curve), -110.0, 1e-9));

            // 噪声底被抬高（−87）但低于阈值：绝对阈值仍只检出真实峰
            var raised = new double[12000];
            for (int i = 0; i < raised.Length; i++) raised[i] = -87.0;
            int[] raisedRows = new int[] { 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000 };
            foreach (int r in raisedRows)
            {
                for (int k = -3; k <= 3; k++)
                {
                    int idx = r + k;
                    if (idx >= 0 && idx < raised.Length) raised[idx] = -25.0 - Math.Abs(k);
                }
            }
            var raisedPeaks = Lga50Metrics.FindPeaks(raised, absolute.PeakThresholdDb,
                absolute.PeakMergeGapRows);
            Check(ref failures, "LGA50：抬升噪声底后仍只检出真实峰", raisedPeaks.Count == 8);
        }
    }
}
