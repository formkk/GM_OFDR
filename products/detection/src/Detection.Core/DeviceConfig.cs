using System;
using System.Globalization;
using System.IO;

namespace Detection.Core
{
    /// <summary>
    /// 上位机全局默认参数（程序目录 config.txt，key=value，# 开头为注释）。
    /// 只提供开机默认值；界面输入优先，运行中不重新读取，改文件后需重启程序。
    /// 电平偏移不在本文件：唯一来源是参考标定 JSON 的 level_offset_db。
    /// </summary>
    public sealed class DeviceConfig
    {
        /// <summary>映讯 GM-IX 内部参考段距离（m）；缺省取实测值。</summary>
        public double InternalReferencePeakM { get; private set; } = 1.089573;

        /// <summary>峰判定阈值（dB，demo 的「RL门限」）。</summary>
        public double PeakThresholdDb { get; private set; } = -77.5;

        /// <summary>空间平均（m）。</summary>
        public uint SpatialAverageM { get; private set; } = 1;

        /// <summary>时间平均（厂商 temporal_average_n；指标表页与曲线页统一显示为「时间平均」）；与 YinXun2ProtocolConstants.DefaultTemporalAverageN 一致。</summary>
        public uint TemporalAverageN { get; private set; } = 4;

        /// <summary>ROI 起点（m，扣除内部参考段后的 DUT 坐标）。</summary>
        public double RoiStartM { get; private set; } = 3.80;

        /// <summary>ROI 终点（m，扣除内部参考段后的 DUT 坐标）。</summary>
        public double RoiEndM { get; private set; } = 11.30;

        /// <summary>显示上限（m）。</summary>
        public double DisplayMaxM { get; private set; } = 12.00;

        /// <summary>读取程序目录下的 config.txt；文件缺失或键非法时使用缺省值。</summary>
        public static DeviceConfig LoadDefault()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "config.txt");
            return Load(path);
        }

        public static DeviceConfig Load(string path)
        {
            var config = new DeviceConfig();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return config;

            double roiStart = config.RoiStartM;
            double roiEnd = config.RoiEndM;

            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();

                double number;
                uint integer;
                if (string.Equals(key, "internal_reference_peak_m", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseDouble(value, 0, double.MaxValue, out number))
                        config.InternalReferencePeakM = number;
                }
                else if (string.Equals(key, "peak_threshold_db", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseDouble(value, -300, 300, out number))
                        config.PeakThresholdDb = number;
                }
                else if (string.Equals(key, "spatial_average_m", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseUInt(value, 1, 20, out integer))
                        config.SpatialAverageM = integer;
                }
                else if (string.Equals(key, "temporal_average_n", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseUInt(value, 1, 100, out integer))
                        config.TemporalAverageN = integer;
                }
                else if (string.Equals(key, "roi_start_m", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseDouble(value, 0, double.MaxValue, out number))
                        roiStart = number;
                }
                else if (string.Equals(key, "roi_end_m", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseDouble(value, 0, double.MaxValue, out number))
                        roiEnd = number;
                }
                else if (string.Equals(key, "display_max_m", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseDouble(value, 0, double.MaxValue, out number) && number > 0)
                        config.DisplayMaxM = number;
                }
            }

            // ROI 必须成对有效：起点 < 终点，否则整组回落到缺省值。
            if (roiEnd > roiStart)
            {
                config.RoiStartM = roiStart;
                config.RoiEndM = roiEnd;
            }
            return config;
        }

        static bool TryParseDouble(string text, double min, double max, out double value)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value)
                && value >= min && value <= max)
            {
                return true;
            }
            value = 0;
            return false;
        }

        static bool TryParseUInt(string text, uint min, uint max, out uint value)
        {
            if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                && value >= min && value <= max)
            {
                return true;
            }
            value = 0;
            return false;
        }
    }
}
