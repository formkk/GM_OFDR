using System;
using System.ComponentModel;
using System.Globalization;
using Detection.Core;
using Detection.Orchestration;

namespace Detection.App.Ocs.ViewModels
{
    /// <summary>
    /// 全局测量设置：电平偏移（dB）只有一份，指标表页与设备调试页共用。
    /// 偏移把曲线从 dB_rel 映射到 dBm，默认取参考标定的显示偏移（映讯约 −90 dB）。
    /// 峰阈值与内部参考段默认值来自程序目录 config.txt。
    /// </summary>
    public sealed class AppSettings : INotifyPropertyChanged
    {
        public static AppSettings Current { get; } = Load();

        string _levelOffsetText;
        string _peakThresholdText;
        string _roiIlSamplePointsText;

        AppSettings(double defaultOffsetDb, DeviceConfig device)
        {
            Device = device;
            _levelOffsetText = defaultOffsetDb.ToString("0.###", CultureInfo.InvariantCulture);
            _peakThresholdText = device.PeakThresholdDb.ToString("0.###", CultureInfo.InvariantCulture);
            _roiIlSamplePointsText = RoiMetrics.DefaultEndWindowPoints.ToString(CultureInfo.InvariantCulture);
            InternalReferencePeakM = device.InternalReferencePeakM;
        }

        /// <summary>程序目录 config.txt 的全局默认参数快照（启动时读取一次）。</summary>
        public DeviceConfig Device { get; }

        /// <summary>映讯 GM-IX 内部参考段距离（m，来自程序目录 config.txt）；曲线与峰表显示时扣除。</summary>
        public double InternalReferencePeakM { get; private set; }

        static AppSettings Load()
        {
            DeviceConfig device;
            try
            {
                device = DeviceConfig.LoadDefault();
            }
            catch (Exception)
            {
                device = new DeviceConfig();
            }

            double offset = 0.0;
            string path = AppPaths.CalibrationPath;
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    offset = YinXun2ReferenceCalibration.Load(path).LevelOffsetDb;
                }
                catch (Exception)
                {
                    offset = 0.0;
                }
            }
            return new AppSettings(offset, device);
        }

        /// <summary>界面输入的电平偏移文本（dB）；非法值按 0 处理。</summary>
        public string LevelOffsetText
        {
            get { return _levelOffsetText; }
            set
            {
                if (_levelOffsetText == value) return;
                _levelOffsetText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelOffsetText)));
            }
        }

        /// <summary>解析后的偏移；空或非法返回 0。</summary>
        public double LevelOffsetDb
        {
            get
            {
                double value;
                if (double.TryParse((_levelOffsetText ?? "").Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value))
                {
                    return value;
                }
                return 0.0;
            }
        }

        /// <summary>界面输入的峰判定阈值文本（dB）；与 demo 的「RL门限」同义。</summary>
        public string PeakThresholdText
        {
            get { return _peakThresholdText; }
            set
            {
                if (_peakThresholdText == value) return;
                _peakThresholdText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PeakThresholdText)));
            }
        }

        /// <summary>界面输入的 IL 取样点数文本：ROI 段差法段首/段尾各取的点数，0~100。</summary>
        public string RoiIlSamplePointsText
        {
            get { return _roiIlSamplePointsText; }
            set
            {
                if (_roiIlSamplePointsText == value) return;
                _roiIlSamplePointsText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RoiIlSamplePointsText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RoiIlSamplePoints)));
            }
        }

        /// <summary>
        /// 解析后的 IL 取样点数：限定 0~100；非法回落到默认 100。
        /// 取 0 时 ROI IL 改用厂商 SDK 汇总结果（OcsResult.InsertionLossDb）。
        /// </summary>
        public int RoiIlSamplePoints
        {
            get
            {
                int value;
                if (!int.TryParse((_roiIlSamplePointsText ?? "").Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out value))
                {
                    return RoiMetrics.DefaultEndWindowPoints;
                }
                if (value < 0) return 0;
                if (value > RoiMetrics.MaxEndWindowPoints) return RoiMetrics.MaxEndWindowPoints;
                return value;
            }
        }

        /// <summary>解析后的峰判定阈值；空或非法回落到 demo 默认 −77.5 dB。</summary>
        public double PeakThresholdDb
        {
            get
            {
                double value;
                if (double.TryParse((_peakThresholdText ?? "").Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value))
                {
                    return value;
                }
                return -77.5;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
