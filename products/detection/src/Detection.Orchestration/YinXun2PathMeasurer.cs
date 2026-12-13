using System;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Orchestration
{
    /// <summary>
    /// 映讯_2 单路测量管线：厂商帧 → 原生轴屏蔽内部段 → 原生 8 峰指标 → 按标定翻译到契约参考系。
    /// 不做重采样；参考系换算只在 <see cref="YinXun2MetricsMapper"/> 里发生一次。
    /// </summary>
    public static class YinXun2PathMeasurer
    {
        /// <summary>
        /// 映讯_2 的原生轴判据：网格步距换原生步距，A/D 经轴传递换到原生轴；
        /// 峰合并间距与平均半窗按 demo 固定行数，与设备无关。
        /// </summary>
        public static Lga50MetricsConfig DefaultNativeMetrics(YinXun2ReferenceCalibration calibration)
        {
            return ToNativeConfig(DefaultReferenceMetrics(), calibration);
        }

        /// <summary>
        /// 参考系判据锚点（历史继承自 GM-IX 参考系基线，只作参考系坐标，不代表接 LGA50 设备）。
        /// </summary>
        public static Lga50MetricsConfig DefaultReferenceMetrics()
        {
            return new Lga50MetricsConfig
            {
                MetersPerRow = 0.000185,
                MarkAM = 4.44,
                MarkDM = 10.6005
            };
        }

        /// <summary>把参考系判据快照派生为本设备的原生轴判据（返回新对象，不改入参）。</summary>
        public static Lga50MetricsConfig ToNativeConfig(Lga50MetricsConfig reference,
            YinXun2ReferenceCalibration calibration)
        {
            if (reference == null) throw new ArgumentNullException("reference");
            if (calibration == null) throw new ArgumentNullException("calibration");
            calibration.Validate();

            Lga50MetricsConfig config = reference.Clone();
            config.MetersPerRow = calibration.YinXunPitchM;
            config.MarkAM = calibration.ToYinXunDistance(reference.MarkAM);
            config.MarkDM = calibration.ToYinXunDistance(reference.MarkDM);
            return config;
        }

        public static PathMetrics Measure(YinXun2Measurement measurement,
            YinXun2ReferenceCalibration calibration, Lga50MetricsConfig referenceConfig,
            int inChannel, int outChannel)
        {
            if (measurement == null) throw new ArgumentNullException("measurement");
            if (calibration == null) throw new ArgumentNullException("calibration");
            if (referenceConfig == null) throw new ArgumentNullException("referenceConfig");
            if (measurement.LevelsDb.Length != measurement.DistanceM.Length)
                throw new ArgumentException("YinXun_2 帧的距离与电平长度不一致");
            if (measurement.LevelsDb.Length < 2)
                throw new ArgumentException("YinXun_2 帧少于 2 个点");

            var levels = (double[])measurement.LevelsDb.Clone();
            YinXun2CurvePreparation.MaskInternalSection(levels, measurement.DistanceM, calibration);
            YinXun2CurvePreparation.ApplyLevelOffset(levels, referenceConfig.LevelOffsetDb);

            Lga50MetricsConfig native = ToNativeConfig(referenceConfig, calibration);
            PathMetrics metrics = Lga50Metrics.Compute(levels, inChannel, outChannel, native);
            return new YinXun2MetricsMapper(calibration).ToReport(metrics);
        }
    }
}
