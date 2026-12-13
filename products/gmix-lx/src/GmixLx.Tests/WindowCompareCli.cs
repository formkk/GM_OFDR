using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using GmixLx.Core;
using GmixLx.Orchestration;
using GmixLx.Vendor;

namespace GmixLx.Tests
{
    /// <summary>
    /// `--compare-window` 入口：用真机曲线 CSV 对比两套行数参数。
    ///   demo 行数：合并 50 行、半窗 250 行（Demo 随包口径）
    ///   物理归一：合并 10 mm、半窗 50 mm 换算到本文件实际步距
    /// 走与生产相同的管线（屏蔽内部段 → 叠加电平偏移 → 原生 8 峰 → 映射到参考系），
    /// 只替换合并间距与半窗两个参数，因此差值可直接归因于行数参数本身。
    ///
    /// CSV 格式：
    ///   单列  —— 每行一个电平（dB），距离按标定步距逐行合成；
    ///   两列  —— 距离(m),电平(dB)，以逗号/分号/制表符/空格分隔；
    ///   首行表头、空行、# 与 // 注释会被跳过。
    /// </summary>
    internal static class WindowCompareCli
    {
        const int DemoMergeRows = 50;
        const int DemoHalfRows = 250;
        const double DemoMergeM = 50 * 0.0002;   // 10 mm
        const double DemoHalfM = 250 * 0.0002;   // 50 mm

        public static int Run(string csvPath, double thresholdDb, double markAM, double markDM,
            string calibrationPath)
        {
            if (string.IsNullOrWhiteSpace(csvPath))
            {
                Console.WriteLine("COMPARE WINDOW: 缺少 CSV 路径");
                return 2;
            }
            if (!File.Exists(csvPath))
            {
                Console.WriteLine("COMPARE WINDOW: 文件不存在 " + csvPath);
                return 2;
            }

            string resolvedCalibration = calibrationPath;
            if (string.IsNullOrWhiteSpace(resolvedCalibration)) resolvedCalibration = ResolveCalibration();
            if (resolvedCalibration == null)
            {
                Console.WriteLine("COMPARE WINDOW: 未找到标定文件 products/gmix-lx/config/yinxun2_reference_calibration.json");
                return 2;
            }

            YinXun2ReferenceCalibration calibration = YinXun2ReferenceCalibration.Load(resolvedCalibration);
            CurveMetricsConfig reference = YinXun2PathMeasurer.DefaultReferenceMetrics();
            if (double.IsNaN(markAM)) markAM = reference.MarkAM;
            if (double.IsNaN(markDM)) markDM = reference.MarkDM;

            double[] axis;
            double[] levels;
            string error;
            double step;
            if (!TryLoadCurve(csvPath, calibration.YinXunPitchM, out axis, out levels, out step, out error))
            {
                Console.WriteLine("COMPARE WINDOW: " + error);
                return 2;
            }

            int mergeNorm = Math.Max(0, (int)Math.Round(DemoMergeM / step));
            int halfNorm = Math.Max(0, (int)Math.Round(DemoHalfM / step));

            Console.WriteLine("== 行数参数对比 ==");
            Console.WriteLine("  文件：" + csvPath);
            Console.WriteLine("  点数 " + levels.Length + "，距离 " + F4(axis[0]) + " ~ " + F4(axis[axis.Length - 1])
                + " m，步距 " + Mm(step) + " mm/行");
            Console.WriteLine("  阈值 " + F2(thresholdDb) + " dBm；电平偏移 " + F2(calibration.LevelOffsetDb)
                + " dB（取标定，与生产一致）；A " + F4(markAM) + " m、D " + F4(markDM)
                + " m（参考系，经标定换到原生轴）");
            Console.WriteLine("  合并：demo " + DemoMergeRows + " 行 = " + Mm(DemoMergeRows * step)
                + " mm  |  norm " + mergeNorm + " 行 = " + Mm(mergeNorm * step) + " mm");
            Console.WriteLine("  半窗：demo " + DemoHalfRows + " 行 = ±" + Mm(DemoHalfRows * step)
                + " mm  |  norm " + halfNorm + " 行 = ±" + Mm(halfNorm * step) + " mm");
            Console.WriteLine();

            PathMetrics demoRaw = Measure(axis, levels, calibration, thresholdDb,
                DemoMergeRows, DemoHalfRows, markAM, markDM, step);
            PathMetrics normRaw = Measure(axis, levels, calibration, thresholdDb,
                mergeNorm, halfNorm, markAM, markDM, step);

            var mapper = new YinXun2MetricsMapper(calibration);
            PrintHeader();
            PrintRow("demo " + DemoMergeRows + "/" + DemoHalfRows, demoRaw, mapper);
            PrintRow("norm " + mergeNorm + "/" + halfNorm, normRaw, mapper);
            PrintDelta(demoRaw, normRaw, mapper);

            Console.WriteLine();
            if (demoRaw.Succeeded && normRaw.Succeeded)
            {
                double delta = Math.Abs(normRaw.IlDut - demoRaw.IlDut) / calibration.DbAlpha;
                Console.WriteLine("  IL-DUT 差值 |Δ| = " + F3(delta) + " dB（统一到参考系）");
                Console.WriteLine(delta < 0.1
                    ? "  结论：差值 < 0.1 dB，半窗宽度对本帧无实质影响"
                    : "  结论：差值 ≥ 0.1 dB，半窗吃到了邻近结构，建议按物理长度归一");
                return 0;
            }

            Console.WriteLine("  结论：至少一套参数判不出 8 峰，本帧不能用于对比");
            return 1;
        }

        /// <summary>与生产同管线，只替换阈值、合并间距、半窗；距离换行用本文件实际步距。</summary>
        static PathMetrics Measure(double[] axis, double[] levels, YinXun2ReferenceCalibration calibration,
            double thresholdDb, int mergeRows, int halfRows, double markAM, double markDM, double step)
        {
            var measurement = new YinXun2Measurement
            {
                DistanceM = axis,
                LevelsDb = levels
            };

            CurveMetricsConfig native = YinXun2PathMeasurer.DefaultNativeMetrics(calibration);
            native.PeakThresholdDb = thresholdDb;
            native.PeakMergeGapRows = mergeRows;
            native.AvgHalfWindowRows = halfRows;
            native.MetersPerRow = step;
            native.MarkAM = calibration.ToYinXunDistance(markAM);
            native.MarkDM = calibration.ToYinXunDistance(markDM);
            // 生产指标表的偏移取界面值（默认来自标定的 level_offset_db，−90）。
            // CSV 是设备原始电平，必须叠加同一偏移后才能与 −77.5 阈值比较。
            native.LevelOffsetDb = calibration.LevelOffsetDb;

            var prepared = (double[])measurement.LevelsDb.Clone();
            YinXun2CurvePreparation.MaskInternalSection(prepared, measurement.DistanceM, calibration);
            YinXun2CurvePreparation.ApplyLevelOffset(prepared, native.LevelOffsetDb);

            return CurveMetrics.Compute(prepared, 1, 1, native);
        }

        /// <summary>
        /// 读曲线 CSV。单列按标定步距合成距离；两列取「距离(m),电平(dB)」。
        /// 第一列步长 ≥ 1 m 视为序号列，直接报错，避免把序号当米制距离算错。
        /// </summary>
        static bool TryLoadCurve(string path, double defaultPitch, out double[] axis, out double[] levels,
            out double step, out string error)
        {
            axis = null;
            levels = null;
            step = defaultPitch;
            error = null;

            var levelList = new List<double>();
            var axisList = new List<double>();
            bool hasAxis = false;
            int lineNo = 0;

            foreach (string raw in File.ReadLines(path))
            {
                lineNo++;
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#' || line.StartsWith("//", StringComparison.Ordinal)) continue;

                string[] parts = line.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                double first;
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out first))
                    continue;   // 表头或文本行

                if (parts.Length >= 2)
                {
                    double second;
                    if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out second))
                    {
                        error = "第 " + lineNo + " 行第二列不是数值：" + line;
                        return false;
                    }
                    if (levelList.Count > 0 && !hasAxis)
                    {
                        error = "第 " + lineNo + " 行起出现两列，但前面已按单列电平解析；请统一格式";
                        return false;
                    }
                    hasAxis = true;
                    axisList.Add(first);
                    levelList.Add(second);
                }
                else
                {
                    if (hasAxis)
                    {
                        error = "第 " + lineNo + " 行只有一列，但前面已按“距离,电平”解析；请统一格式";
                        return false;
                    }
                    levelList.Add(first);
                }
            }

            if (levelList.Count < 2)
            {
                error = "有效数据点不足（" + levelList.Count + "）";
                return false;
            }

            levels = levelList.ToArray();

            if (hasAxis)
            {
                axis = axisList.ToArray();
                for (int i = 1; i < axis.Length; i++)
                {
                    if (!(axis[i] > axis[i - 1]))
                    {
                        error = "第 " + (i + 1) + " 点距离未递增（" + F4(axis[i - 1]) + " → " + F4(axis[i]) + "）";
                        return false;
                    }
                }

                step = (axis[axis.Length - 1] - axis[0]) / (axis.Length - 1);
                if (step >= 1.0)
                {
                    error = "第一列步长 " + F4(step) + " m 过大，疑似序号列；请提供米制距离或只给电平单列";
                    return false;
                }
                if (step <= 0)
                {
                    error = "距离步长非正：" + step.ToString("G6", CultureInfo.InvariantCulture);
                    return false;
                }
                return true;
            }

            axis = new double[levels.Length];
            for (int i = 0; i < axis.Length; i++) axis[i] = i * step;
            return true;
        }

        static void PrintHeader()
        {
            Console.WriteLine("  参数          峰数  " + Pad("IL-DUT", 10) + Pad("IL-IN", 10) + Pad("IL-OUT", 10)
                + Pad("RL-DUT", 10) + Pad("RL-IN", 10) + Pad("RL-OUT", 10)
                + Pad("DUT光程", 10) + "链路长度");
        }

        static void PrintRow(string label, PathMetrics raw, YinXun2MetricsMapper mapper)
        {
            if (!raw.Succeeded)
            {
                Console.WriteLine("  " + Pad(label, 14) + Pad(raw.PeakCount.ToString(), 6) + "不可计算：" + raw.Failure);
                return;
            }

            PathMetrics m = mapper.ToReport(raw);
            Console.WriteLine("  " + Pad(label, 14) + Pad(m.PeakCount.ToString(), 6)
                + Pad(F3(m.IlDut), 10) + Pad(F3(m.IlIn), 10) + Pad(F3(m.IlOut), 10)
                + Pad(F3(m.RlDut), 10) + Pad(F3(m.RlIn), 10) + Pad(F3(m.RlOut), 10)
                + Pad(F4(m.DutPathM), 10) + F4(m.LinkLengthM) + " m");
        }

        static void PrintDelta(PathMetrics demoRaw, PathMetrics normRaw, YinXun2MetricsMapper mapper)
        {
            if (!demoRaw.Succeeded || !normRaw.Succeeded)
            {
                Console.WriteLine("  " + Pad("差值", 14) + Pad("-", 6) + "（存在不可计算项）");
                return;
            }

            PathMetrics a = mapper.ToReport(demoRaw);
            PathMetrics b = mapper.ToReport(normRaw);
            Console.WriteLine("  " + Pad("差值", 14) + Pad("-", 6)
                + Pad(F3(b.IlDut - a.IlDut), 10) + Pad(F3(b.IlIn - a.IlIn), 10) + Pad(F3(b.IlOut - a.IlOut), 10)
                + Pad(F3(b.RlDut - a.RlDut), 10) + Pad(F3(b.RlIn - a.RlIn), 10) + Pad(F3(b.RlOut - a.RlOut), 10)
                + Pad(F4(b.DutPathM - a.DutPathM), 10) + F4(b.LinkLengthM - a.LinkLengthM) + " m");
        }

        static string ResolveCalibration()
        {
            const string relative = "products/gmix-lx/config/yinxun2_reference_calibration.json";
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, relative);
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            return null;
        }

        static string F2(double value)
        {
            return value.ToString("F2", CultureInfo.InvariantCulture);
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
    }
}
