using System;
using System.Collections.Generic;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 历史标定工具：统计噪声底与不同余量下的峰数（现行产品已改为绝对阈值 −77.5 dB，本工具仅作诊断参考）。
    /// 手动运行：<c>--live-calibrate [host]</c>
    /// </summary>
    internal static class LiveCalibrate
    {
        public static int Run(string host)
        {
            double[] margins = new double[] { 15, 20, 25, 30, 35 };

            using (var ofdr = new OfdrClient(new OfdrTcpTransport(host, 4300), 2000, 150, 8000))
            using (var ocs1x8 = new Ocs1x8Client(new OcsSerialTransport("COM4", 9600), 300))
            using (var ocs8x8 = new Ocs8x8Client(new OcsSerialTransport("COM3", 115200), 300))
            {
                ofdr.Connect();
                ocs1x8.Open();
                ocs8x8.Open();
                ofdr.StopAndAwaitQuiet();
                int points = ofdr.QueryPointCount();
                ofdr.SetRawData(true);

                var histogram = new int[margins.Length + 1, 12];   // [margin][peakCount 0..10, 11=更多]
                var eightByMargin = new int[margins.Length];

                Console.WriteLine("IN OUT  median    peaks@margin(" + string.Join("/", margins) + ")");
                bool first = true;
                for (int inChannel = 1; inChannel <= 8; inChannel++)
                {
                    ocs1x8.SetOutput(inChannel);
                    for (int outChannel = 1; outChannel <= 8; outChannel++)
                    {
                        var matrix = new int[8];
                        matrix[inChannel - 1] = outChannel;
                        ocs8x8.SetMatrix(matrix);
                        System.Threading.Thread.Sleep(30);

                        if (!first) { ofdr.Stop(); bool f; ofdr.DrainToFrameBoundary(3000, out f); }
                        ofdr.StartScan();
                        byte[] frame = ofdr.ReadRawFrame(points);
                        first = false;

                        int parseFailures;
                        double[] levels = OfdrClient.ParseRawPoints(frame, points, out parseFailures);
                        double median = Lga50Metrics.NoiseFloorMedian(levels);

                        var counts = new List<string>();
                        for (int mi = 0; mi < margins.Length; mi++)
                        {
                            var peaks = Lga50Metrics.FindPeaks(levels, median + margins[mi], 50);
                            counts.Add(peaks.Count.ToString());
                            int bucket = peaks.Count > 10 ? 11 : peaks.Count;
                            histogram[mi, bucket]++;
                            if (peaks.Count == 8) eightByMargin[mi]++;
                        }
                        Console.WriteLine(string.Format("{0,2} {1,3}  {2,8:F2}   {3}",
                            inChannel, outChannel, median, string.Join(" / ", counts)));
                    }
                }

                Console.WriteLine("");
                for (int mi = 0; mi < margins.Length; mi++)
                {
                    Console.WriteLine("margin " + margins[mi] + " dB => 8-peak routes: " + eightByMargin[mi] + " / 64");
                }

                ofdr.Stop();
                bool found;
                ofdr.DrainToFrameBoundary(3000, out found);
                ofdr.SetRawData(false);
            }
            return 0;
        }

        static double Percentile(double[] values, double q)
        {
            var copy = (double[])values.Clone();
            Array.Sort(copy);
            int index = (int)Math.Round((copy.Length - 1) * q);
            if (index < 0) index = 0;
            if (index >= copy.Length) index = copy.Length - 1;
            return copy[index];
        }
    }
}
