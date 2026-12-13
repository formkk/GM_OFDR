using System;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// C1 真机冒烟（仅手动触发：<c>dotnet run --project ... -- --live-ofdr [host]</c>）。
    /// CI 不执行，夹具路径完全不依赖硬件。
    /// </summary>
    internal static class OfdrLiveSmoke
    {
        public static int Run(string host, int port, double markARow, double markDRow)
        {
            Console.WriteLine("LIVE OFDR smoke: " + host + ":" + port);
            using (var client = new OfdrClient(new OfdrTcpTransport(host, port), 2000, 150, 8000))
            {
                client.Connect();
                Console.WriteLine("  handshake: OSI ok");

                client.StopAndAwaitQuiet();
                Console.WriteLine("  STOP -> quiet");

                int pointCount = client.QueryPointCount();
                Console.WriteLine("  LENGTH = " + pointCount);

                client.SetRawData(true);
                // 顺序与实机验证一致：STOP -> RAW_DATA_ON -> START（RAW_DATA_ON 之后不要再插 STOP）
                client.StartScan();

                byte[] frame = client.ReadRawFrame(pointCount);
                bool foundBoundary;
                client.Stop();
                long drained = client.DrainToFrameBoundary(3000, out foundBoundary);
                client.SetRawData(false);

                int failuresInParse;
                double[] values = OfdrClient.ParseRawPoints(frame, pointCount, out failuresInParse);

                int peak = 0;
                for (int i = 1; i < values.Length; i++)
                {
                    if (values[i] > values[peak]) peak = i;
                }

                Console.WriteLine(string.Format(
                    "  frame: {0} bytes (expected {1}), tail=0x{2:X2}",
                    frame.Length, OfdrProtocolConstants.FrameLength(pointCount), frame[frame.Length - 1]));
                Console.WriteLine(string.Format(
                    "  parse: {0} failures; peak idx={1} dist={2:F3} m level={3:F2} dB",
                    failuresInParse, peak, peak * 0.000185, values[peak]));

                // 按 demo 判据试算 8 峰与 11 列指标（只用于验证判据是否可移植，不参与断言）
                var config = new Lga50MetricsConfig();
                if (markARow > 0 && markDRow > markARow)
                {
                    config.MarkAM = markARow * config.MetersPerRow;
                    config.MarkDM = markDRow * config.MetersPerRow;
                }
                int mergeGap = config.PeakMergeGapRows;
                var peaks = Lga50Metrics.FindPeaks(values, config.PeakThresholdDb, mergeGap);
                Console.WriteLine(string.Format(
                    "  demo peaks(threshold {0} dB, mergeGap {1} rows) = {2}",
                    config.PeakThresholdDb, mergeGap, peaks.Count));
                for (int i = 0; i < peaks.Count && i < 12; i++)
                {
                    Console.WriteLine(string.Format("    peak{0}: idx={1} dist={2:F3} m {3:F2} dB width={4} centroid={5:F1}",
                        i + 1, peaks[i].Index, peaks[i].Index * 0.000185, peaks[i].Db, peaks[i].Width, peaks[i].Centroid));
                }

                PathMetrics metrics = Lga50Metrics.Compute(values, 1, 1, config);
                if (metrics.Succeeded)
                {
                    Console.WriteLine(string.Format(
                        "  metrics: IL-IN={0:F3} IL-DUT={1:F3} IL-OUT={2:F3} RL-IN={3:F3} RL-DUT={4:F3} RL-OUT={5:F3} path={6:F3} m link={7:F3} m",
                        metrics.IlIn, metrics.IlDut, metrics.IlOut, metrics.RlIn, metrics.RlDut, metrics.RlOut,
                        metrics.DutPathM, metrics.LinkLengthM));
                }
                else
                {
                    Console.WriteLine("  metrics: " + metrics.Failure);
                }

                Console.WriteLine("  stop: drained " + drained + " bytes, boundary=" + foundBoundary);

                bool ok = failuresInParse == 0
                          && frame.Length == OfdrProtocolConstants.FrameLength(pointCount)
                          && frame[frame.Length - 1] == OfdrProtocolConstants.FrameTerminator;

                Console.WriteLine(ok ? "LIVE PASS" : "LIVE FAIL");
                return ok ? 0 : 1;
            }
        }
    }
}
