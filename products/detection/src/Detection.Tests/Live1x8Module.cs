using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Detection.Core;
using Detection.Orchestration;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 1×8 单级拓扑现场测量（仅手动触发）：
    /// <c>Detection.Tests --live-1x8-module [host] [com1x8] [chFrom] [chTo] [frames] [settleMs] [outDir]</c>
    ///
    /// 光路：LGA50-D → 1×8 COM → CH1..CH8 → 跳线 → 被测模块（模块断电）。
    /// 与 64 路检测不同，本拓扑不是 8 峰结构，因此只做通用峰事件判读：
    /// 噪声底、阈值、峰位置/电平、末端峰（链路末端）与 8 路一致性。
    /// 曲线纵坐标是 dB 相对电平，**不是标定后的 IL/RL**，报告只给相对值。
    /// </summary>
    internal static class Live1x8Module
    {
        const double MetersPerRow = 0.000185;
        const double NoiseFloorMarginDb = 30.0;
        const double PeakMergeGapM = 0.00925;

        sealed class ChannelResult
        {
            public int Channel;
            public int FramesUsed;
            public double NoiseFloorDb;
            public double ThresholdDb;
            public int PeakCount;
            public double LinkLengthM = double.NaN;
            public double LastPeakDb = double.NaN;
            public double FirstPeakPosM = double.NaN;
            public double FirstPeakDb = double.NaN;
            public string Failure;
            public List<Lga50Peak> Peaks = new List<Lga50Peak>();
            public double[] AveragedDb;
        }

        public static int Run(string host, string com1x8, int chFrom, int chTo, int frames,
            int settleMs, string outDir)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("host 不能为空", "host");
            if (string.IsNullOrWhiteSpace(com1x8)) throw new ArgumentException("com1x8 不能为空", "com1x8");
            if (chFrom < 1 || chTo > 8 || chFrom > chTo)
                throw new ArgumentOutOfRangeException("chFrom", "通道范围必须在 1~8 且 chFrom ≤ chTo");
            if (frames <= 0) throw new ArgumentOutOfRangeException("frames");
            if (settleMs < 0) throw new ArgumentOutOfRangeException("settleMs");
            if (string.IsNullOrWhiteSpace(outDir)) throw new ArgumentException("outDir 不能为空", "outDir");

            Directory.CreateDirectory(outDir);

            var ofdr = new OfdrClient(new OfdrTcpTransport(host, 4300), 2000, 150, 8000);
            var ocs = new Ocs1x8Client(new OcsSerialTransport(com1x8, 9600), 300);
            var results = new List<ChannelResult>();

            string model = "(unknown)";
            string serial = "(unknown)";
            int originalChannel = 0;
            int pointCount = 0;
            bool rawOn = false;
            string startedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

            try
            {
                ofdr.Connect();
                ocs.Open();

                model = ocs.Identify().Model;
                serial = ocs.ReadSerialNumber();
                originalChannel = ocs.QueryState().Output;
                Console.WriteLine("1×8 " + model + " SN=" + serial + " 原始通道=CH" + originalChannel);

                // 先过 STOP 静默门禁：上一会话可能仍在推流，残留半帧会污染 LENGTH 回执
                ofdr.StopAndAwaitQuiet();
                pointCount = ofdr.QueryPointCount();
                Console.WriteLine("LENGTH=" + pointCount + "  点距=" + MetersPerRow + " m  量程≈" +
                    (pointCount * MetersPerRow).ToString("F2", CultureInfo.InvariantCulture) + " m");

                var source = new OfdrCurveSource(ofdr);
                source.Begin();
                rawOn = true;

                for (int ch = chFrom; ch <= chTo; ch++)
                {
                    var row = new ChannelResult { Channel = ch };
                    results.Add(row);
                    Console.WriteLine();
                    Console.WriteLine("CH" + ch + " 切路 …");

                    ocs.SetOutput(ch);
                    if (settleMs > 0) System.Threading.Thread.Sleep(settleMs);

                    int readBack = ocs.QueryState().Output;
                    if (readBack != ch)
                        throw new InvalidOperationException("1×8 回读与请求不一致：请求 CH" + ch + "，回读 CH" + readBack);

                    var framesDb = new List<double[]>();
                    for (int k = 0; k < frames; k++)
                    {
                        string failure;
                        double[] levels = source.TryNextCurve(out failure);
                        if (levels == null)
                        {
                            row.Failure = "第 " + (k + 1) + " 帧采集失败：" + (failure ?? "无曲线");
                            break;
                        }
                        framesDb.Add(levels);
                        File.WriteAllBytes(Path.Combine(outDir, CurveName(ch, k)),
                            LevelsToFrame(levels));
                    }

                    if (framesDb.Count == 0)
                    {
                        if (row.Failure == null) row.Failure = "无有效帧";
                        Console.WriteLine("  FAIL " + row.Failure);
                        continue;
                    }

                    row.FramesUsed = framesDb.Count;
                    row.AveragedDb = AverageDb(framesDb, pointCount, out int badPoints);
                    if (badPoints > 0)
                        row.Failure = "平均后有 " + badPoints + " 点非法";
                    Analyze(row, Path.Combine(outDir, CurveCsvName(ch)));
                    Console.WriteLine("  峰=" + row.PeakCount + "  末端=" +
                        Fmt(row.LinkLengthM) + " m  dB=" + Fmt(row.LastPeakDb) +
                        "  噪声底=" + Fmt(row.NoiseFloorDb) + " dB");
                }
            }
            finally
            {
                try
                {
                    ofdr.Stop();
                    bool found;
                    ofdr.DrainToFrameBoundary(3000, out found);
                    ofdr.AwaitQuiet();
                    if (rawOn) ofdr.SetRawData(false);
                }
                catch (Exception ex) { Console.WriteLine("收尾: " + ex.Message); }

                try
                {
                    if (originalChannel >= 1 && originalChannel <= 8)
                    {
                        ocs.SetOutput(originalChannel);
                        Console.WriteLine("已还原 1×8 通道=CH" + ocs.QueryState().Output);
                    }
                }
                catch (Exception ex) { Console.WriteLine("还原失败: " + ex.Message); }

                WriteSummary(outDir, host, com1x8, model, serial, pointCount, frames, settleMs,
                    startedUtc, results);
                WriteReport(outDir, host, com1x8, model, serial, pointCount, frames, settleMs,
                    startedUtc, results);

                ofdr.Dispose();
                ocs.Dispose();
            }

            int measured = 0;
            foreach (ChannelResult r in results) if (r.PeakCount > 0) measured++;
            Console.WriteLine();
            Console.WriteLine("完成：" + measured + "/" + results.Count + " 路有反射事件；输出目录 " + outDir);
            return measured == results.Count ? 0 : 1;
        }

        static void Analyze(ChannelResult row, string curveCsvPath)
        {
            double[] levels = row.AveragedDb;
            row.NoiseFloorDb = Lga50Metrics.NoiseFloorMedian(levels);
            row.ThresholdDb = row.NoiseFloorDb + NoiseFloorMarginDb;
            int mergeGap = (int)Math.Round(PeakMergeGapM / MetersPerRow);

            row.Peaks = Lga50Metrics.FindPeaks(levels, row.ThresholdDb, mergeGap);
            row.PeakCount = row.Peaks.Count;
            if (row.PeakCount > 0)
            {
                Lga50Peak first = row.Peaks[0];
                Lga50Peak last = row.Peaks[row.PeakCount - 1];
                row.FirstPeakPosM = first.Centroid * MetersPerRow;
                row.FirstPeakDb = first.Db;
                row.LinkLengthM = last.Centroid * MetersPerRow;
                row.LastPeakDb = last.Db;
            }

            var text = new StringBuilder();
            text.AppendLine("distance_m,level_db");
            for (int i = 0; i < levels.Length; i++)
            {
                text.Append((i * MetersPerRow).ToString("F5", CultureInfo.InvariantCulture));
                text.Append(',');
                text.Append(levels[i].ToString("F2", CultureInfo.InvariantCulture));
                text.Append('\n');
            }
            File.WriteAllText(curveCsvPath, text.ToString(), new UTF8Encoding(false));
        }

        static double[] AverageDb(List<double[]> frames, int pointCount, out int badPoints)
        {
            var sum = new double[pointCount];
            var count = new int[pointCount];
            foreach (double[] frame in frames)
            {
                int n = Math.Min(pointCount, frame.Length);
                for (int i = 0; i < n; i++)
                {
                    double v = frame[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    sum[i] += Math.Pow(10.0, v / 10.0);
                    count[i]++;
                }
            }

            badPoints = 0;
            var avg = new double[pointCount];
            for (int i = 0; i < pointCount; i++)
            {
                if (count[i] == 0) { avg[i] = double.NaN; badPoints++; continue; }
                avg[i] = 10.0 * Math.Log10(sum[i] / count[i]);
            }
            return avg;
        }

        static byte[] LevelsToFrame(double[] levels)
        {
            var text = new StringBuilder(levels.Length * 10);
            for (int i = 0; i < levels.Length; i++)
                text.Append(levels[i].ToString("F2", CultureInfo.InvariantCulture)).Append('\n');
            return Encoding.ASCII.GetBytes(text.ToString());
        }

        static string CurveCsvName(int ch)
        {
            return "curve_ch" + ch.ToString("00", CultureInfo.InvariantCulture) + ".csv";
        }

        static string CurveName(int ch, int frame)
        {
            return "raw_ch" + ch.ToString("00", CultureInfo.InvariantCulture) +
                "_" + frame.ToString("000", CultureInfo.InvariantCulture) + ".txt";
        }

        static string Fmt(double value)
        {
            return double.IsNaN(value) ? "NaN" : value.ToString("F3", CultureInfo.InvariantCulture);
        }

        static void WriteSummary(string outDir, string host, string com1x8, string model, string serial,
            int pointCount, int frames, int settleMs, string startedUtc, List<ChannelResult> results)
        {
            var csv = new StringBuilder();
            csv.AppendLine("channel,frames,noise_floor_db,threshold_db,peak_count,link_length_m," +
                "first_peak_pos_m,first_peak_db,last_peak_db,failure,peak_positions_m,peak_dbs");
            foreach (ChannelResult r in results)
            {
                var pos = new List<string>();
                var db = new List<string>();
                foreach (Lga50Peak p in r.Peaks)
                {
                    pos.Add((p.Centroid * MetersPerRow).ToString("F3", CultureInfo.InvariantCulture));
                    db.Add(p.Db.ToString("F2", CultureInfo.InvariantCulture));
                }
                csv.AppendLine(string.Join(",",
                    r.Channel.ToString(CultureInfo.InvariantCulture),
                    r.FramesUsed.ToString(CultureInfo.InvariantCulture),
                    Fmt(r.NoiseFloorDb), Fmt(r.ThresholdDb),
                    r.PeakCount.ToString(CultureInfo.InvariantCulture),
                    Fmt(r.LinkLengthM), Fmt(r.FirstPeakPosM), Fmt(r.FirstPeakDb), Fmt(r.LastPeakDb),
                    (r.Failure ?? "").Replace(",", ";"),
                    string.Join(";", pos), string.Join(";", db)));
            }
            File.WriteAllText(Path.Combine(outDir, "summary.csv"), csv.ToString(), new UTF8Encoding(false));

            File.WriteAllText(Path.Combine(outDir, "meta.txt"),
                "host=" + host + Environment.NewLine +
                "com_1x8=" + com1x8 + Environment.NewLine +
                "model=" + model + Environment.NewLine +
                "sn=" + serial + Environment.NewLine +
                "point_count=" + pointCount.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                "meters_per_row=" + MetersPerRow.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                "frames_per_channel=" + frames.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                "settle_ms=" + settleMs.ToString(CultureInfo.InvariantCulture) + Environment.NewLine +
                "started_utc=" + startedUtc + Environment.NewLine +
                "finished_utc=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine,
                new UTF8Encoding(false));
        }

        static void WriteReport(string outDir, string host, string com1x8, string model, string serial,
            int pointCount, int frames, int settleMs, string startedUtc, List<ChannelResult> results)
        {
            var md = new StringBuilder();
            md.AppendLine("# 1×8 单级拓扑现场测量报告");
            md.AppendLine();
            md.AppendLine("| 项 | 值 |");
            md.AppendLine("|---|---|");
            md.AppendLine("| 时间（UTC） | " + startedUtc + " |");
            md.AppendLine("| OFDR | " + host + ":4300 |");
            md.AppendLine("| OCS | " + model + "（SN " + serial + "，" + com1x8 + " @ 9600） |");
            md.AppendLine("| 点数 / 点距 | " + pointCount + " / 185 µm（量程≈" +
                (pointCount * MetersPerRow).ToString("F2", CultureInfo.InvariantCulture) + " m） |");
            md.AppendLine("| 每通道帧数 / 切路等待 | " + frames + " / " + settleMs + " ms |");
            md.AppendLine("| 峰判据 | 中位噪声底 + " + NoiseFloorMarginDb.ToString("F0", CultureInfo.InvariantCulture) +
                " dB，合并间距 " + (PeakMergeGapM * 1000).ToString("F1", CultureInfo.InvariantCulture) + " mm |");
            md.AppendLine();

            md.AppendLine("## 汇总");
            md.AppendLine();
            md.AppendLine("| CH | 帧 | 噪声底 dB | 峰数 | 首峰位置 m | 末端位置 m | 末端电平 dB | 失败 |");
            md.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (ChannelResult r in results)
            {
                md.AppendLine("| " + r.Channel + " | " + r.FramesUsed + " | " + Fmt(r.NoiseFloorDb) + " | " +
                    r.PeakCount + " | " + Fmt(r.FirstPeakPosM) + " | " + Fmt(r.LinkLengthM) + " | " +
                    Fmt(r.LastPeakDb) + " | " + (r.Failure ?? "") + " |");
            }
            md.AppendLine();

            double median = MedianLinkLength(results, out int withPeaks);
            md.AppendLine("## 8 路一致性");
            md.AppendLine();
            if (withPeaks == 0)
            {
                md.AppendLine("没有任何通道检出过阈峰：链路无回光或全程低于阈值，需先检查接线与模块是否上电/端面是否被吸收。");
            }
            else
            {
                md.AppendLine("- 有末端峰的通道：" + withPeaks + "/" + results.Count);
                md.AppendLine("- 末端位置中位数：" + Fmt(median) + " m");
                foreach (ChannelResult r in results)
                {
                    if (r.PeakCount == 0) continue;
                    double devMm = (r.LinkLengthM - median) * 1000.0;
                    md.AppendLine("- CH" + r.Channel + " 偏差 " + devMm.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) +
                        " mm" + (Math.Abs(devMm) > 10 ? "  **> 10 mm，需核查跳线/端口**" : ""));
                }
            }
            md.AppendLine();

            md.AppendLine("## 各通道峰事件");
            md.AppendLine();
            foreach (ChannelResult r in results)
            {
                md.AppendLine("### CH" + r.Channel);
                md.AppendLine();
                if (r.PeakCount == 0)
                {
                    md.AppendLine("无过阈峰。");
                    md.AppendLine();
                    continue;
                }
                md.AppendLine("| # | 位置 m | 峰值 dB | 宽度 mm |");
                md.AppendLine("|---|---|---|---|");
                for (int i = 0; i < r.Peaks.Count; i++)
                {
                    Lga50Peak p = r.Peaks[i];
                    md.AppendLine("| " + (i + 1) + " | " +
                        (p.Centroid * MetersPerRow).ToString("F3", CultureInfo.InvariantCulture) + " | " +
                        p.Db.ToString("F2", CultureInfo.InvariantCulture) + " | " +
                        (p.Width * MetersPerRow * 1000.0).ToString("F1", CultureInfo.InvariantCulture) + " |");
                }
                md.AppendLine();
            }

            md.AppendLine("## 口径与局限");
            md.AppendLine();
            md.AppendLine("- 曲线纵坐标是设备原始 dB 相对电平，不是 dBm，也不是标定后的回损；本报告不给绝对 IL/RL。");
            md.AppendLine("- 峰位置 = 质心 × 185 µm，物理距离；末端峰位置即该路光纤末端（模块连接处）的距离。");
            md.AppendLine("- 8 根跳线等长、模块端面反射相近时，OFDR 只能证明“每路连通”，不能把 CH 号映射到模块的具体端口标签；");
            md.AppendLine("  口序对应需做到口标签已知的基线，或逐口拔插复测。");
            md.AppendLine("- 模块必须断电；模块 TX 发光进 OFDR 会饱和或损坏探测器。");
            md.AppendLine();

            File.WriteAllText(Path.Combine(outDir, "report.md"), md.ToString(), new UTF8Encoding(false));
        }

        static double MedianLinkLength(List<ChannelResult> results, out int withPeaks)
        {
            var values = new List<double>();
            foreach (ChannelResult r in results)
                if (r.PeakCount > 0 && !double.IsNaN(r.LinkLengthM)) values.Add(r.LinkLengthM);
            withPeaks = values.Count;
            if (values.Count == 0) return double.NaN;
            values.Sort();
            return values[values.Count / 2];
        }
    }
}
