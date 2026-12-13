using System;
using System.Globalization;
using System.IO;
using Detection.Core;
using Detection.Orchestration;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 离线复算昊衡 11-13 的 64 路：读 capture 目录的原始帧（8 帧功率域平均），
    /// 用与在线完全相同的 <see cref="Lga50Metrics"/> 与判据输出 11 列，供与映讯_2 对照。
    /// 手动运行：<c>--offline-lga50-table [captureDir]</c>
    /// </summary>
    internal static class OfflineLga50Table
    {
        public static int Run(string captureDir)
        {
            string dir = string.IsNullOrEmpty(captureDir)
                ? YinXun2LiveSmoke.Resolve("CNN/data/rawdata/capture_20261113_142707")
                : captureDir;
            if (dir == null || !Directory.Exists(dir))
            {
                Console.WriteLine("LGA50 OFFLINE FATAL: 找不到数据目录");
                return 2;
            }

            Lga50MetricsConfig config = Lga50Station.DefaultMetrics();
            Console.WriteLine("IN,OUT,IL-IN,IL-DUT,IL-OUT,RL-IN,RL-DUT,RL-OUT,PATH,LINK,PEAKS,FRAMES,FAILURE");

            for (int inChannel = 1; inChannel <= 8; inChannel++)
            {
                for (int outChannel = 1; outChannel <= 8; outChannel++)
                {
                    string pathDir = Path.Combine(dir,
                        "in" + inChannel.ToString("00") + "_out" + outChannel.ToString("00"));
                    if (!Directory.Exists(pathDir))
                    {
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1},,,,,,,,,,,缺目录", inChannel, outChannel));
                        continue;
                    }

                    string[] files = Directory.GetFiles(pathDir, "frame_*.bin");
                    Array.Sort(files, StringComparer.Ordinal);
                    int used;
                    string error;
                    double[] levels = AveragePower(files, out used, out error);
                    if (levels == null)
                    {
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1},,,,,,,,,,,{2}", inChannel, outChannel, error));
                        continue;
                    }

                    PathMetrics m = Lga50Metrics.Compute(levels, inChannel, outChannel, config);
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12}",
                        inChannel, outChannel,
                        Fmt(m.IlIn), Fmt(m.IlDut), Fmt(m.IlOut),
                        Fmt(m.RlIn), Fmt(m.RlDut), Fmt(m.RlOut),
                        Fmt(m.DutPathM), Fmt(m.LinkLengthM),
                        m.PeakCount, used, m.Failure ?? "ok"));
                }
            }
            return 0;
        }

        static string Fmt(double value)
        {
            return double.IsNaN(value) ? "" : value.ToString("F3", CultureInfo.InvariantCulture);
        }

        /// <summary>把同目录的多帧按功率域平均（契约 R-03），返回 dB。</summary>
        static double[] AveragePower(string[] files, out int used, out string error)
        {
            used = 0;
            error = null;
            if (files == null || files.Length == 0)
            {
                error = "无帧文件";
                return null;
            }

            double[] sum = null;
            for (int i = 0; i < files.Length; i++)
            {
                byte[] frame = File.ReadAllBytes(files[i]);
                int pointCount = (frame.Length - 1) / OfdrProtocolConstants.BytesPerPoint;
                if (pointCount <= 0 || OfdrProtocolConstants.FrameLength(pointCount) != frame.Length)
                {
                    error = "帧长异常：" + Path.GetFileName(files[i]);
                    return null;
                }

                int failures;
                double[] levels = OfdrClient.ParseRawPoints(frame, pointCount, out failures);
                if (failures > 0)
                {
                    error = "解析失败 " + failures + " 点：" + Path.GetFileName(files[i]);
                    return null;
                }

                if (sum == null)
                {
                    sum = new double[pointCount];
                }
                else if (levels.Length != sum.Length)
                {
                    error = "帧点数不一致";
                    return null;
                }

                for (int k = 0; k < levels.Length; k++)
                {
                    sum[k] += Math.Pow(10.0, levels[k] / 10.0);
                }
                used++;
            }

            double[] average = new double[sum.Length];
            for (int k = 0; k < sum.Length; k++)
            {
                average[k] = 10.0 * Math.Log10(sum[k] / used);
            }
            return average;
        }
    }
}
