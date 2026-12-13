using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Detection.Core;
using Detection.Orchestration;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 同一检测路的帧间漂移对比：逐帧噪声底、8 峰峰位/电平、IL-DUT/RL-DUT，
    /// 以及相邻帧的曲线 RMS 差与相关系数；再汇总全部 64 路。
    /// 手动运行：<c>--compare-drift [yxDir] [lgaDir] [in] [out] [frames]</c>
    /// </summary>
    internal static class OfdrDriftCompare
    {
        const double YinPitch = 0.0004258363425773126;
        const double LgaPitch = 0.000185;
        const double AxisA = 0.964511776;
        const double AxisBM = 1.089573026;

        sealed class DeviceDrift
        {
            public string Name;
            public double Pitch;
            public int Points;
            public double Margin;
            public int GapRows;
            public List<double>[] Noise = new List<double>[0];
            public List<double>[] IlDut = new List<double>[0];
            public List<double>[] RlDut = new List<double>[0];
            public List<double>[] PeakPosMaxMm = new List<double>[0];
            public List<double>[] PeakLvlMaxDb = new List<double>[0];
            public List<double>[] RmsDb = new List<double>[0];
            public List<double>[] Corr = new List<double>[0];

            // 选定路径的逐帧明细
            public List<double> DetailNoise = new List<double>();
            public List<double> DetailIl = new List<double>();
            public List<double> DetailRl = new List<double>();

            // 全部路径的 IL-DUT 逐帧均值与单调性计数
            public double[] FrameIlSum;
            public int[] FrameIlCount;
            public int TrendUp;
            public int TrendDown;
            public int TrendFlat;
        }

        public static int Run(string yxDir, string lgaDir, int inChannel, int outChannel, int frames)
        {
            if (frames < 2) frames = 4;
            if (inChannel < 1 || inChannel > 8) inChannel = 1;
            if (outChannel < 1 || outChannel > 8) outChannel = 1;
            if (string.IsNullOrEmpty(yxDir)) yxDir = FindLatestCapture();
            if (string.IsNullOrEmpty(lgaDir))
                lgaDir = YinXun2LiveSmoke.Resolve("CNN/data/rawdata/capture_20261113_142707");
            string calibPath = YinXun2LiveSmoke.Resolve(
                "products/detection/config/yinxun2_reference_calibration.json");
            if (yxDir == null || lgaDir == null || calibPath == null)
            {
                Console.WriteLine("DRIFT FATAL: 数据目录或标定缺失");
                return 2;
            }

            YinXun2ReferenceCalibration calibration = YinXun2ReferenceCalibration.Load(calibPath);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "DRIFT  path=IN{0}/OUT{1}  frames={2}", inChannel, outChannel, frames));
            Console.WriteLine("YX : " + yxDir);
            Console.WriteLine("LGA: " + lgaDir);

            var yx = new DeviceDrift
            {
                Name = "映讯_2", Pitch = YinPitch, Points = 160000, Margin = 22.0, GapRows = 22
            };
            var lga = new DeviceDrift
            {
                Name = "LGA50", Pitch = LgaPitch, Points = 82152, Margin = 30.0, GapRows = 50
            };
            Init(yx, frames);
            Init(lga, frames);

            Analyze(yx, yxDir, frames, inChannel, outChannel, true, calibration);
            Analyze(lga, lgaDir, frames, inChannel, outChannel, false, calibration);

            PrintDetail(yx, lga);
            PrintSummary(yx, lga, frames);
            return 0;
        }

        static void Init(DeviceDrift d, int frames)
        {
            int steps = frames - 1;
            d.Noise = NewLists(steps); d.IlDut = NewLists(steps); d.RlDut = NewLists(steps);
            d.PeakPosMaxMm = NewLists(steps); d.PeakLvlMaxDb = NewLists(steps);
            d.RmsDb = NewLists(steps); d.Corr = NewLists(steps);
            d.FrameIlSum = new double[frames];
            d.FrameIlCount = new int[frames];
        }

        static List<double>[] NewLists(int n)
        {
            var lists = new List<double>[n];
            for (int i = 0; i < n; i++) lists[i] = new List<double>();
            return lists;
        }

        static string FindLatestCapture()
        {
            string root = YinXun2LiveSmoke.Resolve("devices/yinxun2/capture");
            if (root == null || !Directory.Exists(root)) return null;
            string[] dirs = Directory.GetDirectories(root, "full64_*");
            Array.Sort(dirs, StringComparer.Ordinal);
            return dirs.Length == 0 ? null : dirs[dirs.Length - 1];
        }

        static void Analyze(DeviceDrift d, string dir, int frames, int detailIn, int detailOut,
            bool yinXun, YinXun2ReferenceCalibration calibration)
        {
            Lga50MetricsConfig reference = Lga50Station.DefaultMetrics();
            double regionStartM = yinXun ? AxisA * 1.0 + AxisBM : 1.0;
            double regionEndM = yinXun ? AxisA * 11.5 + AxisBM : 11.5;
            for (int inChannel = 1; inChannel <= 8; inChannel++)
            {
                for (int outChannel = 1; outChannel <= 8; outChannel++)
                {
                    string pathDir = Path.Combine(dir,
                        "in" + inChannel.ToString("00") + "_out" + outChannel.ToString("00"));
                    if (!Directory.Exists(pathDir)) continue;

                    var raw = new double[frames][];
                    var processed = new double[frames][];
                    var metrics = new PathMetrics[frames];
                    var noise = new double[frames];
                    bool complete = true;

                    for (int f = 0; f < frames; f++)
                    {
                        string file = Path.Combine(pathDir, "frame_" + f.ToString("000") + ".bin");
                        if (!File.Exists(file)) { complete = false; break; }
                        raw[f] = yinXun ? ReadDoubles(file) : ReadLgaAscii(file);
                        if (raw[f] == null || raw[f].Length != d.Points) { complete = false; break; }

                        double[] levels = (double[])raw[f].Clone();
                        if (yinXun)
                        {
                            YinXun2CurvePreparation.MaskInternalSection(levels, Axis(levels.Length, d.Pitch), calibration);
                            YinXun2CurvePreparation.ApplyLevelOffset(levels, calibration.LevelOffsetDb);
                        }
                        processed[f] = levels;
                        noise[f] = MedianRange(levels, d.Pitch, 5.0, 11.0);
                        metrics[f] = yinXun
                            ? YinXun2PathMeasurer.Measure(
                                new YinXun2Measurement
                                {
                                    LevelsDb = (double[])raw[f].Clone(),
                                    DistanceM = Axis(raw[f].Length, d.Pitch),
                                    AverageReady = true
                                },
                                calibration, reference, inChannel, outChannel)
                            : Lga50Metrics.Compute(raw[f], inChannel, outChannel, reference);
                    }
                    if (!complete) continue;

                    bool allMetrics = true;
                    for (int f = 0; f < frames; f++) if (!metrics[f].Succeeded) allMetrics = false;
                    if (allMetrics)
                    {
                        for (int f = 0; f < frames; f++)
                        {
                            d.FrameIlSum[f] += metrics[f].IlDut;
                            d.FrameIlCount[f]++;
                        }
                        int up = 0, down = 0;
                        for (int step = 0; step < frames - 1; step++)
                        {
                            double delta = metrics[step + 1].IlDut - metrics[step].IlDut;
                            if (delta > 0) up++;
                            else if (delta < 0) down++;
                        }
                        if (up == frames - 1) d.TrendUp++;
                        else if (down == frames - 1) d.TrendDown++;
                        else d.TrendFlat++;
                    }

                    for (int step = 0; step < frames - 1; step++)
                    {
                        d.Noise[step].Add(Math.Abs(noise[step + 1] - noise[step]));
                        if (metrics[step].Succeeded && metrics[step + 1].Succeeded)
                        {
                            d.IlDut[step].Add(Math.Abs(metrics[step + 1].IlDut - metrics[step].IlDut));
                            d.RlDut[step].Add(Math.Abs(metrics[step + 1].RlDut - metrics[step].RlDut));
                        }

                        var p0 = Peaks(processed[step], d);
                        var p1 = Peaks(processed[step + 1], d);
                        if (p0.Count == 8 && p1.Count == 8)
                        {
                            double maxPos = 0, maxLvl = 0;
                            for (int k = 0; k < 8; k++)
                            {
                                double x0 = yinXun
                                    ? (p0[k].Centroid * d.Pitch - AxisBM) / AxisA
                                    : p0[k].Centroid * d.Pitch;
                                double x1 = yinXun
                                    ? (p1[k].Centroid * d.Pitch - AxisBM) / AxisA
                                    : p1[k].Centroid * d.Pitch;
                                maxPos = Math.Max(maxPos, Math.Abs(x1 - x0) * 1000.0);
                                maxLvl = Math.Max(maxLvl, Math.Abs(p1[k].Db - p0[k].Db));
                            }
                            d.PeakPosMaxMm[step].Add(maxPos);
                            d.PeakLvlMaxDb[step].Add(maxLvl);
                        }

                        d.RmsDb[step].Add(RmsRange(raw[step], raw[step + 1], d.Pitch, regionStartM, regionEndM));
                        d.Corr[step].Add(PearsonRange(raw[step], raw[step + 1], d.Pitch, regionStartM, regionEndM));
                    }

                    if (inChannel == detailIn && outChannel == detailOut)
                    {
                        for (int f = 0; f < frames; f++)
                        {
                            d.DetailNoise.Add(noise[f]);
                            d.DetailIl.Add(metrics[f].Succeeded ? metrics[f].IlDut : double.NaN);
                            d.DetailRl.Add(metrics[f].Succeeded ? metrics[f].RlDut : double.NaN);
                        }
                    }
                }
            }
        }

        static double[] Axis(int count, double pitch)
        {
            var axis = new double[count];
            for (int i = 0; i < count; i++) axis[i] = i * pitch;
            return axis;
        }

        static List<Lga50Peak> Peaks(double[] levels, DeviceDrift d)
        {
            double threshold = Lga50Metrics.NoiseFloorMedian(levels) + d.Margin;
            return Lga50Metrics.FindPeaks(levels, threshold, d.GapRows);
        }

        static double[] ReadDoubles(string file)
        {
            byte[] bytes = File.ReadAllBytes(file);
            var values = new double[bytes.Length / 8];
            Buffer.BlockCopy(bytes, 0, values, 0, values.Length * 8);
            return values;
        }

        static double[] ReadLgaAscii(string file)
        {
            byte[] bytes = File.ReadAllBytes(file);
            int points = (bytes.Length - 1) / OfdrProtocolConstants.BytesPerPoint;
            if (points <= 0) return null;
            int failures;
            return OfdrClient.ParseRawPoints(bytes, points, out failures);
        }

        static double MedianRange(double[] levels, double pitch, double startM, double endM)
        {
            int i0 = Math.Max(0, (int)Math.Round(startM / pitch));
            int i1 = Math.Min(levels.Length - 1, (int)Math.Round(endM / pitch));
            if (i1 < i0) return double.NaN;
            var copy = new double[i1 - i0 + 1];
            Array.Copy(levels, i0, copy, 0, copy.Length);
            Array.Sort(copy);
            return copy[copy.Length / 2];
        }

        static double RmsRange(double[] a, double[] b, double pitch, double startM, double endM)
        {
            int i0 = Math.Max(0, (int)Math.Round(startM / pitch));
            int i1 = Math.Min(a.Length - 1, (int)Math.Round(endM / pitch));
            double sum = 0;
            int n = 0;
            for (int i = i0; i <= i1; i++)
            {
                double d = b[i] - a[i];
                sum += d * d;
                n++;
            }
            return n == 0 ? double.NaN : Math.Sqrt(sum / n);
        }

        static double PearsonRange(double[] a, double[] b, double pitch, double startM, double endM)
        {
            int i0 = Math.Max(0, (int)Math.Round(startM / pitch));
            int i1 = Math.Min(a.Length - 1, (int)Math.Round(endM / pitch));
            double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
            int n = 0;
            for (int i = i0; i <= i1; i++)
            {
                sa += a[i]; sb += b[i]; saa += a[i] * a[i]; sbb += b[i] * b[i]; sab += a[i] * b[i];
                n++;
            }
            if (n < 3) return double.NaN;
            double cov = n * sab - sa * sb;
            double va = n * saa - sa * sa;
            double vb = n * sbb - sb * sb;
            if (va <= 0 || vb <= 0) return double.NaN;
            return cov / Math.Sqrt(va * vb);
        }

        static double Median(List<double> values)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var copy = new List<double>(values);
            copy.Sort();
            return copy[copy.Count / 2];
        }

        static double P95(List<double> values)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var copy = new List<double>(values);
            copy.Sort();
            int index = (int)Math.Round((copy.Count - 1) * 0.95);
            if (index >= copy.Count) index = copy.Count - 1;
            return copy[index];
        }

        static string P(double v, string fmt)
        {
            return double.IsNaN(v) ? "n/a" : v.ToString(fmt, CultureInfo.InvariantCulture);
        }

        static void PrintDetail(DeviceDrift yx, DeviceDrift lga)
        {
            Console.WriteLine("");
            Console.WriteLine("==== 选定路径逐帧 ====");
            Console.WriteLine("帧 | 映讯噪声 | 映讯IL-DUT | 映讯RL-DUT | 昊衡噪声 | 昊衡IL-DUT | 昊衡RL-DUT");
            int frames = Math.Max(yx.DetailNoise.Count, lga.DetailNoise.Count);
            for (int f = 0; f < frames; f++)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0} | {1} | {2} | {3} | {4} | {5} | {6}",
                    f,
                    f < yx.DetailNoise.Count ? P(yx.DetailNoise[f], "F2") : "-",
                    f < yx.DetailIl.Count ? P(yx.DetailIl[f], "F3") : "-",
                    f < yx.DetailRl.Count ? P(yx.DetailRl[f], "F2") : "-",
                    f < lga.DetailNoise.Count ? P(lga.DetailNoise[f], "F2") : "-",
                    f < lga.DetailIl.Count ? P(lga.DetailIl[f], "F3") : "-",
                    f < lga.DetailRl.Count ? P(lga.DetailRl[f], "F2") : "-"));
            }
        }

        static void PrintSummary(DeviceDrift yx, DeviceDrift lga, int frames)
        {
            Console.WriteLine("");
            Console.WriteLine("==== 64 路 IL-DUT 逐帧均值与单调性 ====");
            PrintTrend(yx, frames);
            PrintTrend(lga, frames);
            Console.WriteLine("");
            Console.WriteLine("==== 64 路 相邻帧 |Δ| 汇总（中位 / P95） ====");
            Console.WriteLine("指标 | 映讯_2 | 昊衡 LGA50");
            PrintRow("噪声底 dB", yx.Noise, lga.Noise);
            PrintRow("峰位最大 Δ mm", yx.PeakPosMaxMm, lga.PeakPosMaxMm);
            PrintRow("峰电平最大 Δ dB", yx.PeakLvlMaxDb, lga.PeakLvlMaxDb);
            PrintRow("IL-DUT Δ dB", yx.IlDut, lga.IlDut);
            PrintRow("RL-DUT Δ dB", yx.RlDut, lga.RlDut);
            PrintRow("曲线 RMS Δ dB", yx.RmsDb, lga.RmsDb);
            PrintRow("帧间相关", yx.Corr, lga.Corr);
        }

        static void PrintTrend(DeviceDrift d, int frames)
        {
            var values = new List<string>();
            for (int f = 0; f < frames; f++)
            {
                values.Add(d.FrameIlCount[f] == 0
                    ? "n/a"
                    : (d.FrameIlSum[f] / d.FrameIlCount[f]).ToString("F3", CultureInfo.InvariantCulture));
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: 逐帧均值 [{1}]  严格单调: 升 {2} / 降 {3} / 非单调 {4}",
                d.Name, string.Join(", ", values), d.TrendUp, d.TrendDown, d.TrendFlat));
        }

        static void PrintRow(string name, List<double>[] a, List<double>[] b)
        {
            var fa = Flatten(a);
            var fb = Flatten(b);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0} | {1} / {2} | {3} / {4}",
                name, P(Median(fa), "F3"), P(P95(fa), "F3"), P(Median(fb), "F3"), P(P95(fb), "F3")));
        }

        static List<double> Flatten(List<double>[] lists)
        {
            var result = new List<double>();
            foreach (var list in lists) result.AddRange(list);
            return result;
        }
    }
}
