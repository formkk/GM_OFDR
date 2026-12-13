using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 双机离线对比：映讯_2 全量采集目录 vs 昊衡 11-13 capture 目录。
    /// 统计轴参数、按帧取数时间、跨帧稳定性、帧内基线斜率/前后半差、帧间趋势与帧间相关。
    /// 手动运行：<c>--compare-ofdr [yxDir] [lgaDir] [frames]</c>
    /// </summary>
    internal static class OfdrDeviceCompare
    {
        const double YinPitch = 0.0004258363425773126;
        const double LgaPitch = 0.000185;
        const double AxisA = 0.964511776;
        const double AxisBM = 1.089573026;
        const double YxMaskNativeM = 1.2826;

        public sealed class Summary
        {
            public string Name;
            public int Paths;
            public int FramesTotal;
            public int FramesWith8;
            public double Seconds;
            public double Pitch;
            public int Points;
            public double RangeM;
            public List<double> AcquireMs = new List<double>();
            public List<double> PeakPosStdMm = new List<double>();
            public List<double> PeakLvlStdDb = new List<double>();
            public List<double> NoiseStdDb = new List<double>();
            public List<double> NoiseMedianDb = new List<double>();
            // 峰噪比：本帧 DUT 峰电平 − 同帧无峰区间噪声底（两机同口径；剔除参考系 <0.5 m 的内部/零距峰）
            public List<double> PeakToNoiseMaxDb = new List<double>();
            public List<double> PeakToNoiseMedDb = new List<double>();
            public List<double> FrameCorr = new List<double>();
            public List<double> IntraSlopeDbPer10m = new List<double>();
            public List<double> HalfDiffDb = new List<double>();
            public List<double> FrameTrendDbPerFrame = new List<double>();
        }

        public static int Run(string yxDir, string lgaDir, int frames)
        {
            if (frames <= 0) frames = 4;
            if (string.IsNullOrEmpty(yxDir)) yxDir = FindLatestCapture();
            if (string.IsNullOrEmpty(lgaDir))
                lgaDir = YinXun2LiveSmoke.Resolve("CNN/data/rawdata/capture_20261113_142707");
            if (yxDir == null || !Directory.Exists(yxDir) || lgaDir == null || !Directory.Exists(lgaDir))
            {
                Console.WriteLine("COMPARE FATAL: 数据目录不存在");
                return 2;
            }

            Console.WriteLine("YX : " + yxDir);
            Console.WriteLine("LGA: " + lgaDir + "  frames=" + frames);

            string calibPath = YinXun2LiveSmoke.Resolve(
                "products/detection/config/yinxun2_reference_calibration.json");
            YinXun2ReferenceCalibration calibration = calibPath == null
                ? null
                : YinXun2ReferenceCalibration.Load(calibPath);
            double yxOffset = calibration == null ? 0.0 : calibration.LevelOffsetDb;
            double yxAlpha = calibration == null ? 1.0 : calibration.DbAlpha;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "映讯显示刻度偏移: {0:F1} dB; dB 斜率 α={1:F4}", yxOffset, yxAlpha));

            Summary yx = Analyze("YinXun_2", yxDir, frames, true, yxOffset);
            Summary lga = Analyze("LGA50", lgaDir, frames, false, 0.0);

            Print(yx);
            Print(lga);
            PrintCompare(yx, lga, yxAlpha);
            return 0;
        }

        static string FindLatestCapture()
        {
            string root = YinXun2LiveSmoke.Resolve("devices/yinxun2/capture");
            if (root == null || !Directory.Exists(root)) return null;
            string[] dirs = Directory.GetDirectories(root, "full64_*");
            Array.Sort(dirs, StringComparer.Ordinal);
            return dirs.Length == 0 ? null : dirs[dirs.Length - 1];
        }

        static Summary Analyze(string name, string dir, int frames, bool yinXun, double levelOffsetDb)
        {
            var s = new Summary
            {
                Name = name,
                Pitch = yinXun ? YinPitch : LgaPitch,
                Points = yinXun ? 160000 : 82152,
                FramesTotal = 64 * frames,
                FramesWith8 = 0
            };
            s.RangeM = (s.Points - 1) * s.Pitch;

            // 参考系区间 1.0~11.5 m；映讯换回原生索引
            double regionStartM = yinXun ? RefToNative(1.0) : 1.0;
            double regionEndM = yinXun ? RefToNative(11.5) : 11.5;
            double quietStartM = yinXun ? 20.0 : 12.0;
            double quietEndM = yinXun ? 60.0 : 15.0;
            double margin = yinXun ? 22.0 : 30.0;
            int gap = yinXun ? 22 : 50;

            long started = Environment.TickCount64;
            for (int inChannel = 1; inChannel <= 8; inChannel++)
            {
                for (int outChannel = 1; outChannel <= 8; outChannel++)
                {
                    string pathDir = Path.Combine(dir,
                        "in" + inChannel.ToString("00") + "_out" + outChannel.ToString("00"));
                    if (!Directory.Exists(pathDir)) continue;

                    double[][] levels = new double[frames][];
                    int loaded = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        string file = Path.Combine(pathDir, "frame_" + f.ToString("000") + ".bin");
                        if (!File.Exists(file)) continue;
                        levels[f] = yinXun ? ReadDoubles(file) : ReadLgaAscii(file);
                        if (levels[f] != null && levels[f].Length == s.Points) loaded++;
                    }
                    if (loaded < frames) continue;
                    s.Paths++;

                    // 噪声底（映讯叠加 GUI 偏移后的显示刻度）
                    var noise = new double[frames];
                    for (int f = 0; f < frames; f++)
                    {
                        noise[f] = MedianRange(levels[f], s.Pitch, quietStartM, quietEndM) + levelOffsetDb;
                    }
                    s.NoiseMedianDb.Add(MedianOf(noise));
                    s.NoiseStdDb.Add(Std(noise));

                    // 峰稳定性（按生产口径屏蔽内部段）
                    var peaksPerFrame = new List<List<Lga50Peak>>();
                    for (int f = 0; f < frames; f++)
                    {
                        double[] masked = (double[])levels[f].Clone();
                        if (yinXun) MaskInternal(masked, s.Pitch);
                        double threshold = Lga50Metrics.NoiseFloorMedian(masked) + margin;
                        var peaks = Lga50Metrics.FindPeaks(masked, threshold, gap);
                        peaksPerFrame.Add(peaks);
                        if (peaks.Count == 8) s.FramesWith8++;

                        // 峰噪比：同上，剔除参考系 <0.5 m 的内部/零距峰，保持两机峰集合同口径
                        if (peaks.Count > 0)
                        {
                            double peakMax = double.MinValue;
                            var dutLevels = new List<double>();
                            foreach (var p in peaks)
                            {
                                double refM = (p.Centroid * s.Pitch - AxisBM) / AxisA;
                                if (refM < 0.5) continue;
                                if (p.Db > peakMax) peakMax = p.Db;
                                dutLevels.Add(p.Db);
                            }
                            if (dutLevels.Count > 0)
                            {
                                dutLevels.Sort();
                                double floorRaw = noise[f] - levelOffsetDb;
                                s.PeakToNoiseMaxDb.Add(peakMax - floorRaw);
                                s.PeakToNoiseMedDb.Add(dutLevels[dutLevels.Count / 2] - floorRaw);
                            }
                        }
                    }
                    bool allEight = true;
                    foreach (var p in peaksPerFrame) if (p.Count != 8) allEight = false;
                    if (allEight)
                    {
                        for (int k = 0; k < 8; k++)
                        {
                            var positions = new double[frames];
                            var levelsAtPeak = new double[frames];
                            for (int f = 0; f < frames; f++)
                            {
                                positions[f] = peaksPerFrame[f][k].Centroid * s.Pitch;
                                levelsAtPeak[f] = peaksPerFrame[f][k].Db;
                            }
                            s.PeakPosStdMm.Add(Std(positions) * 1000.0);
                            s.PeakLvlStdDb.Add(Std(levelsAtPeak));
                        }
                    }

                    // 帧间相关（参考系 1~11.5 m）
                    if (frames >= 2)
                    {
                        s.FrameCorr.Add(PearsonRange(levels[0], levels[1], s.Pitch, regionStartM, regionEndM));
                    }

                    // 帧内基线斜率与前后半差（0.5 m 分箱中位）
                    var bin0 = BinMedians(levels[0], s.Pitch, regionStartM, regionEndM, 0.5);
                    s.IntraSlopeDbPer10m.Add(SlopePer10m(bin0));
                    int half = bin0.Count / 2;
                    s.HalfDiffDb.Add(MedianOf(bin0.GetRange(0, half)) - MedianOf(bin0.GetRange(half, bin0.Count - half)));

                    // 帧间趋势：每帧区域内中位电平
                    var frameMedians = new double[frames];
                    for (int f = 0; f < frames; f++)
                        frameMedians[f] = MedianRange(levels[f], s.Pitch, regionStartM, regionEndM);
                    s.FrameTrendDbPerFrame.Add(SlopePerStep(frameMedians));
                }
            }

            ReadAcquireTimes(s, dir);
            s.Seconds = (Environment.TickCount64 - started) / 1000.0;
            return s;
        }

        static void ReadAcquireTimes(Summary s, string dir)
        {
            string file = Path.Combine(dir, "scans.csv");
            if (!File.Exists(file)) return;
            string[] lines = File.ReadAllLines(file);
            for (int i = 1; i < lines.Length; i++)
            {
                string[] parts = lines[i].Split(',');
                if (parts.Length < 4) continue;
                double ms;
                if (double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out ms))
                    s.AcquireMs.Add(ms);
            }
        }

        static double RefToNative(double refM)
        {
            return AxisA * refM + AxisBM;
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

        static void MaskInternal(double[] levels, double pitch)
        {
            int count = Math.Min(levels.Length, (int)Math.Ceiling(YxMaskNativeM / pitch));
            if (count <= 0 || count >= levels.Length) return;
            double median = MedianRange(levels, pitch, (count + 1) * pitch, (levels.Length - 1) * pitch);
            for (int i = 0; i < count; i++) levels[i] = median;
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

        static List<double> BinMedians(double[] levels, double pitch, double startM, double endM, double binM)
        {
            var result = new List<double>();
            for (double m = startM; m + binM <= endM; m += binM)
            {
                result.Add(MedianRange(levels, pitch, m, m + binM));
            }
            return result;
        }

        static double SlopePer10m(List<double> bins)
        {
            // 以 0.5 m 为步长线性拟合，返回 dB/10m
            int n = bins.Count;
            if (n < 3) return double.NaN;
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                double x = i * 0.5;
                sx += x; sy += bins[i]; sxx += x * x; sxy += x * bins[i];
            }
            double denom = n * sxx - sx * sx;
            if (denom == 0) return double.NaN;
            double slope = (n * sxy - sx * sy) / denom;
            return slope * 10.0;
        }

        static double SlopePerStep(double[] values)
        {
            int n = values.Length;
            if (n < 2) return double.NaN;
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                sx += i; sy += values[i]; sxx += i * i; sxy += i * values[i];
            }
            double denom = n * sxx - sx * sx;
            if (denom == 0) return double.NaN;
            return (n * sxy - sx * sy) / denom;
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

        static double Std(double[] values)
        {
            if (values.Length < 2) return double.NaN;
            double mean = 0;
            for (int i = 0; i < values.Length; i++) mean += values[i];
            mean /= values.Length;
            double sum = 0;
            for (int i = 0; i < values.Length; i++)
            {
                double d = values[i] - mean;
                sum += d * d;
            }
            return Math.Sqrt(sum / (values.Length - 1));
        }

        static double MedianOf(IEnumerable<double> values)
        {
            var list = new List<double>();
            foreach (double v in values) if (!double.IsNaN(v)) list.Add(v);
            if (list.Count == 0) return double.NaN;
            list.Sort();
            return list[list.Count / 2];
        }

        static string P(double v, string fmt)
        {
            return double.IsNaN(v) ? "n/a" : v.ToString(fmt, CultureInfo.InvariantCulture);
        }

        static void Print(Summary s)
        {
            Console.WriteLine("");
            Console.WriteLine("==== " + s.Name + " ====");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "轴: 点数 {0}, 步长 {1:F6} mm, 量程 {2:F3} m", s.Points, s.Pitch * 1000.0, s.RangeM));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "路径 {0}/64, 8峰帧 {1}/{2}", s.Paths, s.FramesWith8, s.FramesTotal));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "取帧时间 ms: 中位 {0}, P95 {1}, 最大 {2}",
                P(Percentile(s.AcquireMs, 0.5), "F0"), P(Percentile(s.AcquireMs, 0.95), "F0"),
                s.AcquireMs.Count == 0 ? "n/a" : Max(s.AcquireMs).ToString("F0", CultureInfo.InvariantCulture)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "峰位跨帧σ mm(中位): {0};  峰电平σ dB(中位): {1}",
                P(MedianOf(s.PeakPosStdMm), "F3"), P(MedianOf(s.PeakLvlStdDb), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "噪声底 dB(中位): {0};  跨帧σ dB(中位): {1}",
                P(MedianOf(s.NoiseMedianDb), "F1"), P(MedianOf(s.NoiseStdDb), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "峰噪比 dB(中位-峰/最强-峰): {0} / {1};  P10 {2}, P90 {3};  样本 {4}",
                P(MedianOf(s.PeakToNoiseMedDb), "F2"),
                P(MedianOf(s.PeakToNoiseMaxDb), "F2"),
                P(Percentile(s.PeakToNoiseMedDb, 0.10), "F2"),
                P(Percentile(s.PeakToNoiseMedDb, 0.90), "F2"),
                s.PeakToNoiseMedDb.Count));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "帧间相关(中位): {0};  帧内基线斜率 dB/10m(中位): {1};  前后半差 dB(中位): {2}",
                P(MedianOf(s.FrameCorr), "F2"), P(MedianOf(s.IntraSlopeDbPer10m), "F2"),
                P(MedianOf(s.HalfDiffDb), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "帧间趋势 dB/帧(中位): {0};  分析耗时 {1:F1} s",
                P(MedianOf(s.FrameTrendDbPerFrame), "F3"), s.Seconds));
        }

        static void PrintCompare(Summary yx, Summary lga, double yxAlpha)
        {
            Console.WriteLine("");
            Console.WriteLine("==== 对比摘要 ====");
            Console.WriteLine("指标 | 映讯_2 | 昊衡 LGA50");
            Console.WriteLine("点数 | " + yx.Points + " | " + lga.Points);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "步长 mm | {0:F6} | {1:F6}",
                yx.Pitch * 1000, lga.Pitch * 1000));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "量程 m | {0:F3} | {1:F3}",
                yx.RangeM, lga.RangeM));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "取帧中位 ms | {0} | {1}",
                P(Percentile(yx.AcquireMs, 0.5), "F0"), "n/a（文档 450~801）"));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "峰位σ mm | {0} | {1}",
                P(MedianOf(yx.PeakPosStdMm), "F3"), P(MedianOf(lga.PeakPosStdMm), "F3")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "峰电平σ dB | {0} | {1}",
                P(MedianOf(yx.PeakLvlStdDb), "F2"), P(MedianOf(lga.PeakLvlStdDb), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "噪声σ dB | {0} | {1}",
                P(MedianOf(yx.NoiseStdDb), "F2"), P(MedianOf(lga.NoiseStdDb), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "峰噪比 dB(中位-峰) | {0} | {1}（差 {2:F2}；α 归一后 {3:F2}）",
                P(MedianOf(yx.PeakToNoiseMedDb), "F2"), P(MedianOf(lga.PeakToNoiseMedDb), "F2"),
                MedianOf(yx.PeakToNoiseMedDb) - MedianOf(lga.PeakToNoiseMedDb),
                MedianOf(yx.PeakToNoiseMedDb) / yxAlpha - MedianOf(lga.PeakToNoiseMedDb)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "峰噪比 dB(最强-峰) | {0} | {1}（差 {2:F2}；α 归一后 {3:F2}）",
                P(MedianOf(yx.PeakToNoiseMaxDb), "F2"), P(MedianOf(lga.PeakToNoiseMaxDb), "F2"),
                MedianOf(yx.PeakToNoiseMaxDb) - MedianOf(lga.PeakToNoiseMaxDb),
                MedianOf(yx.PeakToNoiseMaxDb) / yxAlpha - MedianOf(lga.PeakToNoiseMaxDb)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "帧间相关 | {0} | {1}",
                P(MedianOf(yx.FrameCorr), "F2"), P(MedianOf(lga.FrameCorr), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "帧内斜率 dB/10m | {0} | {1}",
                P(MedianOf(yx.IntraSlopeDbPer10m), "F2"), P(MedianOf(lga.IntraSlopeDbPer10m), "F2")));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "帧间趋势 dB/帧 | {0} | {1}",
                P(MedianOf(yx.FrameTrendDbPerFrame), "F3"), P(MedianOf(lga.FrameTrendDbPerFrame), "F3")));
        }

        static double Percentile(List<double> values, double q)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var copy = new List<double>(values);
            copy.Sort();
            int index = (int)Math.Round((copy.Count - 1) * q);
            if (index < 0) index = 0;
            if (index >= copy.Count) index = copy.Count - 1;
            return copy[index];
        }

        static double Max(List<double> values)
        {
            double max = double.MinValue;
            foreach (double v in values) if (v > max) max = v;
            return max;
        }
    }
}
