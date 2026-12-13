using System;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Orchestration
{
    /// <summary>
    /// 台架装配：把 LGA50 与两台 OCS 的传输实现在编排层组装好，
    /// App 只依赖本类与 <see cref="MetricTableRunner"/>，不直接接触 Vendor（分层约束）。
    /// </summary>
    public sealed class Lga50Station : IDisposable
    {
        readonly OfdrClient _ofdr;
        readonly Ocs1x8Client _ocs1x8;
        readonly Ocs8x8Client _ocs8x8;

        Lga50Station(OfdrClient ofdr, Ocs1x8Client ocs1x8, Ocs8x8Client ocs8x8, MetricTableRunner runner)
        {
            _ofdr = ofdr;
            _ocs1x8 = ocs1x8;
            _ocs8x8 = ocs8x8;
            Runner = runner;
        }

        public MetricTableRunner Runner { get; private set; }

        /// <summary>默认判据参数（与 demo 一致：绝对阈值 −77.5、50 行合并、250 行半窗）。</summary>
        public static Lga50MetricsConfig DefaultMetrics()
        {
            return new Lga50MetricsConfig
            {
                MetersPerRow = 0.000185,   // 实测点距（TBD-04）
                MarkAM = 4.44,             // ≈24000 行，落在第 3、4 峰之间
                MarkDM = 10.6005           // ≈57300 行，落在第 7、8 峰之间
            };
        }

        /// <summary>建连并打开两台 OCS。</summary>
        public static Lga50Station Create(string ofdrHost, string port1x8, string port8x8)
        {
            return Create(ofdrHost, port1x8, port8x8, DefaultMetrics());
        }

        /// <summary>建连并按指定判据参数装配（A/D 已在调用方换算为行号）。</summary>
        public static Lga50Station Create(string ofdrHost, string port1x8, string port8x8,
            Lga50MetricsConfig metrics)
        {
            var ofdr = new OfdrClient(new OfdrTcpTransport(ofdrHost, 4300), 2000, 150, 8000);
            var ocs1x8 = new Ocs1x8Client(new OcsSerialTransport(port1x8, 9600), 300);
            var ocs8x8 = new Ocs8x8Client(new OcsSerialTransport(port8x8, 115200), 300);

            try
            {
                ofdr.Connect();
                ocs1x8.Open();
                ocs8x8.Open();
            }
            catch
            {
                ofdr.Dispose();
                ocs1x8.Dispose();
                ocs8x8.Dispose();
                throw;
            }

            var source = new OfdrCurveSource(ofdr);
            return new Lga50Station(ofdr, ocs1x8, ocs8x8,
                new MetricTableRunner(source, ocs1x8, ocs8x8, metrics));
        }

        public void Dispose()
        {
            _ofdr.Dispose();
            _ocs1x8.Dispose();
            _ocs8x8.Dispose();
        }
    }
}
