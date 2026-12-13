using System;
using System.Threading;
using Detection.Core;
using Detection.Orchestration;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// MVP 真机联调（仅手动触发）：
    /// <c>Detection.Tests --live-table [host] [inFrom] [inTo] [outFrom] [outTo] [samples]</c>
    /// 采集 64 路（或指定子集），算 11 列指标并把 CSV 写到 %TEMP%。
    /// </summary>
    internal static class LiveTable
    {
        public static int Run(string host, int inFrom, int inTo, int outFrom, int outTo, int samples)
        {
            Console.WriteLine(string.Format("LIVE TABLE {0}  IN {1}~{2}  OUT {3}~{4}  samples={5}",
                host, inFrom, inTo, outFrom, outTo, samples));

            var metricsConfig = new Lga50MetricsConfig
            {
                MetersPerRow = 0.000185,      // 实测点距（TBD-04）
                MarkAM = 4.44,                // 落在第 3、4 峰之间（LGA50 重锚定）
                MarkDM = 10.6005              // 落在第 7、8 峰之间
            };
            var options = new MetricTableOptions
            {
                SamplesPerPath = samples,
                SettleMs = 50
            };

            using (var ofdr = new OfdrClient(new OfdrTcpTransport(host, 4300), 2000, 150, 8000))
            using (var ocs1x8 = new Ocs1x8Client(new OcsSerialTransport("COM4", 9600), 300))
            using (var ocs8x8 = new Ocs8x8Client(new OcsSerialTransport("COM3", 115200), 300))
            {
                ofdr.Connect();
                ocs1x8.Open();
                ocs8x8.Open();

                var runner = new MetricTableRunner(new OfdrCurveSource(ofdr), ocs1x8, ocs8x8, metricsConfig);
                MetricTableResult result = runner.Run(inFrom, inTo, outFrom, outTo, options,
                    row => Console.WriteLine(string.Format(
                        "  IN={0} OUT={1}  IL-IN={2,7:F3} IL-DUT={3,7:F3} IL-OUT={4,7:F3}  RL-IN={5,8:F3} RL-DUT={6,8:F3} RL-OUT={7,8:F3}  path={8:F3} link={9:F3}  {10}",
                        row.InChannel, row.OutChannel, row.IlIn, row.IlDut, row.IlOut,
                        row.RlIn, row.RlDut, row.RlOut, row.DutPathM, row.LinkLengthM,
                        row.Failure ?? "ok")),
                    CancellationToken.None);

                string csv = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lga50_metrics.csv");
                MetricTableCsv.Write(csv, result.Rows);

                Console.WriteLine(string.Format("rows={0} valid={1} failed={2} elapsed={3} ms",
                    result.Rows.Count, result.ValidPaths, result.FailedPaths, result.DurationMs));
                Console.WriteLine("csv: " + csv);
                return result.FailedPaths == 0 ? 0 : 1;
            }
        }
    }
}
