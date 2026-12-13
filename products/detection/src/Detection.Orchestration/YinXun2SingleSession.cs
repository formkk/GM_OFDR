using System;
using System.Collections.Generic;
using System.Diagnostics;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Orchestration
{
    /// <summary>单帧调试结果：原生轴 + 参考系电平（已叠加显示偏移）+ ROI 汇总值 + ROI 内峰表。</summary>
    public sealed class YinXun2SingleFrame
    {
        public double[] DistanceM = new double[0];

        /// <summary>线性功率前缀和（长度 = 点数 + 1），供 ROI RL 的区间积分 O(1) 重算。</summary>
        public double[] PowerPrefix = new double[0];
        public double[] LevelsDb = new double[0];

        /// <summary>原生轴步距（m），用于把峰质心换算成距离；随空间平均变化。</summary>
        public double PitchM;

        /// <summary>距离轴起点（m），通常为 0。</summary>
        public double AxisStartM;

        public double RoiStartM;
        public double RoiEndM;

        /// <summary>ROI 汇总插入损耗（取样点数 &gt; 0 时为本地段差法结果，= 0 时为厂商汇总值）。</summary>
        public double RoiIlDb = double.NaN;

        /// <summary>厂商 ROI 汇总插入损耗（OcsResult.InsertionLossDb），仅取样点数 = 0 时使用。</summary>
        public double VendorRoiIlDb = double.NaN;

        /// <summary>本帧采集时实际下发的原生 ROI（m）；用于判断缓存厂商 IL 是否仍对应当前 ROI。</summary>
        public double AcquiredRoiStartM = double.NaN;
        public double AcquiredRoiEndM = double.NaN;

        /// <summary>ROI 汇总回损（原始 reflection_db 口径，非计量量）。</summary>
        public double RoiRlDb = double.NaN;

        public uint AverageCount;
        public double AcquireMs;

        /// <summary>本帧使用的峰阈值（曲线中位 + 余量）。</summary>
        public double ThresholdDb;

        /// <summary>全量程的峰（位置 = Centroid × 步距，单位 m），不受 ROI 影响。</summary>
        public List<Lga50Peak> Peaks = new List<Lga50Peak>();
    }

    /// <summary>
    /// 映讯_2 单路调试会话：只打开设备并取 ready 帧，不涉及 OCS、标定变换与指标表。
    /// App 只依赖本类，不接触 Vendor 类型（分层约束）。
    /// </summary>
    public sealed class YinXun2SingleSession : IDisposable
    {
        /// <summary>单帧等待 ready 的超时；n=4 时约 0.65 s 一帧，留足余量。</summary>
        public const int ReadyTimeoutMs = 15000;

        /// <summary>事件表起点：0 m 附近的直流/内部伪峰不计入峰表。</summary>
        public const double PeakStartM = 0.05;

        /// <summary>
        /// 近端屏蔽宽度（m）：只压掉设备内部/连接器残余峰本身（实测约 0.002 m），
        /// 取值贴近该残余，避免误伤 0~0.05 m 内可能存在的真实短反射。
        /// </summary>
        public const double NearEndMaskM = 0.005;

        readonly YinXun2Client _client;
        bool _disposed;

        readonly double _levelOffsetDb;

        /// <summary>设备内部参考段距离（m）：显示与峰表扣除该距离，使 DUT 从 0 m 起算。</summary>
        readonly double _internalReferencePeakM;

        YinXun2SingleSession(YinXun2Client client, uint spatialAverageM, uint temporalAverageN,
            double roiStartM, double roiEndM, double levelOffsetDb, double internalReferencePeakM)
        {
            _client = client;
            SpatialAverageM = spatialAverageM;
            TemporalAverageN = temporalAverageN;
            RoiStartM = roiStartM;
            RoiEndM = roiEndM;
            _levelOffsetDb = levelOffsetDb;
            _internalReferencePeakM = internalReferencePeakM;
        }

        public uint SpatialAverageM { get; private set; }

        public uint TemporalAverageN { get; private set; }

        public double RoiStartM { get; private set; }

        public double RoiEndM { get; private set; }

        /// <summary>会话是否已释放；被其它页面关闭后，上层需重新 Open 才能继续采集。</summary>
        public bool IsDisposed
        {
            get { return _disposed; }
        }

        /// <summary>打开设备并按给定 ROI 建立会话；m/n 由调用方显式给出，不猜默认值。</summary>
        public static YinXun2SingleSession Open(string sdkDirectory,
            uint spatialAverageM, uint temporalAverageN, double roiStartM, double roiEndM,
            double levelOffsetDb = 0.0, double internalReferencePeakM = 0.0)
        {
            if (string.IsNullOrWhiteSpace(sdkDirectory))
                throw new ArgumentException("映讯 SDK 目录不能为空", "sdkDirectory");

            var client = new YinXun2Client(new YinXun2NativeSdk());
            try
            {
                client.Open(sdkDirectory, spatialAverageM, temporalAverageN);
                client.SetAnalysisRoi(roiStartM, roiEndM);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            return new YinXun2SingleSession(client, spatialAverageM, temporalAverageN,
                roiStartM, roiEndM, levelOffsetDb, internalReferencePeakM);
        }

        /// <summary>运行中修改 ROI；m/n 变更需要重新打开会话。</summary>
        public void SetRoi(double startM, double endM)
        {
            _client.SetAnalysisRoi(startM, endM);
            RoiStartM = startM;
            RoiEndM = endM;
        }

        /// <summary>
        /// 取一帧 ready 数据，在整条曲线上按“绝对阈值 thresholdDb、合并间距 mergeGapRows”找峰。
        /// 峰表覆盖全量程，不随 ROI 变化；ROI 汇总沿用厂商值（2 参兼容路径）。
        /// 电平叠加参考标定的显示偏移，与厂商 GUI 和指标表同一参考系。
        /// </summary>
        public YinXun2SingleFrame Acquire(double thresholdDb, int mergeGapRows)
        {
            return AcquireCore(thresholdDb, mergeGapRows, 0, true);
        }

        /// <summary>
        /// 取一帧 ready 数据，并用本地段差法计算 ROI IL/RL。
        /// <paramref name="roiIlWindowPoints"/> 为段首/段尾取样点数（0~100）；
        /// ≤ 0 时 IL 改用厂商汇总值，RL 仍按段内线性功率积分。
        /// </summary>
        public YinXun2SingleFrame Acquire(double thresholdDb, int mergeGapRows, int roiIlWindowPoints)
        {
            return AcquireCore(thresholdDb, mergeGapRows, roiIlWindowPoints, false);
        }

        YinXun2SingleFrame AcquireCore(double thresholdDb, int mergeGapRows,
            int roiIlWindowPoints, bool legacyVendorRoi)
        {
            if (_disposed) throw new ObjectDisposedException("YinXun2SingleSession");
            if (mergeGapRows < 0) throw new ArgumentOutOfRangeException("mergeGapRows");

            var watch = Stopwatch.StartNew();
            YinXun2Measurement measurement = _client.AcquireReady(ReadyTimeoutMs);
            watch.Stop();

            double[] levels = (double[])measurement.LevelsDb.Clone();
            YinXun2CurvePreparation.ApplyLevelOffset(levels, _levelOffsetDb);

            // 近端死区（DUT 0~0.005 m）是设备内部/连接器残余：压到中位电平，
            // 既不在图上留下接触峰，也不会被 FindPeaks 当成事件。
            YinXun2CurvePreparation.MaskNearEnd(levels, measurement.DistanceM,
                _internalReferencePeakM, NearEndMaskM);

            // 点距以厂商返回的距离轴为准：空间平均 m 会改变点数与步距，
            // 不能再用固定 425.8 µm，否则距离轴会按 m 倍缩小。
            double pitch = YinXun2ProtocolConstants.PitchM;
            double axisStartM = -_internalReferencePeakM;
            if (measurement.DistanceM != null && measurement.DistanceM.Length > 1)
            {
                double nativeStart = measurement.DistanceM[0];
                double span = measurement.DistanceM[measurement.DistanceM.Length - 1] - nativeStart;
                double step = span / (measurement.DistanceM.Length - 1);
                if (step > 0) pitch = step;
                axisStartM = nativeStart - _internalReferencePeakM;
            }

            List<Lga50Peak> all = Lga50Metrics.FindPeaks(levels, thresholdDb, mergeGapRows);

            var peaks = new List<Lga50Peak>();
            foreach (Lga50Peak peak in all)
            {
                // 内部参考段及其之前的事件不进峰表；对外峰从 0 m 附近开始计。
                if (peak.Centroid * pitch >= _internalReferencePeakM + PeakStartM) peaks.Add(peak);
            }

            double roiIlDb;
            double roiRlDb;
            if (legacyVendorRoi)
            {
                roiIlDb = measurement.InsertionLossDb;
                roiRlDb = measurement.ReturnLossDb;
            }
            else
            {
                RoiMetrics.Compute(levels, measurement.DistanceM, RoiStartM, RoiEndM,
                    out roiIlDb, out roiRlDb, null, all, roiIlWindowPoints);
                // 取样点数 = 0：关闭本地段差法，改用厂商汇总值。
                if (roiIlWindowPoints <= 0) roiIlDb = measurement.InsertionLossDb;
            }

            var frame = new YinXun2SingleFrame
            {
                DistanceM = measurement.DistanceM,
                PowerPrefix = RoiMetrics.BuildPowerPrefix(levels),
                LevelsDb = levels,
                PitchM = pitch,
                AxisStartM = axisStartM,
                RoiStartM = RoiStartM,
                RoiEndM = RoiEndM,
                RoiIlDb = roiIlDb,
                RoiRlDb = roiRlDb,
                VendorRoiIlDb = measurement.InsertionLossDb,
                AcquiredRoiStartM = RoiStartM,
                AcquiredRoiEndM = RoiEndM,
                AverageCount = measurement.AverageCount,
                AcquireMs = watch.Elapsed.TotalMilliseconds,
                ThresholdDb = thresholdDb,
                Peaks = peaks
            };
            return frame;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _client.Dispose();
        }
    }
}
