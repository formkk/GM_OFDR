using System;
using System.Collections.Generic;

namespace Detection.Core.Puf
{
    /// <summary>
    /// 跳线窗口提取：锚定 P8（OUT 段）与近端 P7，末端后撤 5 mm 后按原生 2048 点切 4 个滚动窗，
    /// 与 devices/yinxun2/tools/yx2_jumper_windows.py 的 process_route 同口径。
    /// 只读输入电平数组，输出已归一化的 float32 窗口；不做 IO。
    /// </summary>
    public static class PufWindowExtractor
    {
        public const int WindowPoints = 2048;
        public const int WindowsPerSegment = 4;
        public const int MaWindow = 4;

        /// <summary>P8 锚点搜索窗（参考系 m），与 yx2_jumper_windows.py 一致。</summary>
        public const double P8StartM = 10.80;
        public const double P8EndM = 12.75;

        /// <summary>P7 近端搜索窗（参考系 m）。</summary>
        public const double P7StartM = 9.75;
        public const double P7EndM = 10.55;

        /// <summary>OUT 段锚点跨距允许范围（参考系 m）。</summary>
        public const double MinSpanRefM = 0.9;
        public const double MaxSpanRefM = 2.3;

        /// <summary>末端后撤与近端保护距离（原生 m）。</summary>
        public const double GuardM = 0.005;
        public const double NearGuardM = 0.005;

        /// <summary>
        /// 从原生轴电平提取 OUT 段 4 个窗口。
        /// </summary>
        /// <param name="levelsDb">原生轴电平；索引 i 对应原生距离 axisStartM + i×pitchM。</param>
        /// <param name="axisStartM">数组首点的原生距离（m）。</param>
        /// <param name="pitchM">原生点距（m）。</param>
        /// <param name="calibration">参考↔原生换算（ToYinXunDistance / AxisA）。</param>
        /// <param name="failure">失败原因；成功时为 null。</param>
        /// <returns>4×2048 的归一化窗口；失败时返回 null。</returns>
        public static float[][] Extract(double[] levelsDb, double axisStartM, double pitchM,
            YinXun2ReferenceCalibration calibration, out string failure)
        {
            if (levelsDb == null) throw new ArgumentNullException("levelsDb");
            if (calibration == null) throw new ArgumentNullException("calibration");
            if (!(pitchM > 0)) throw new ArgumentOutOfRangeException("pitchM");

            failure = null;
            if (levelsDb.Length < WindowPoints)
            {
                failure = "电平点数不足 " + WindowPoints + "（实际 " + levelsDb.Length + "）";
                return null;
            }

            double anchorPos;
            if (!MaxInWindow(levelsDb, axisStartM, pitchM, calibration, P8StartM, P8EndM,
                    out anchorPos))
            {
                failure = "P8 锚点窗口内无峰";
                return null;
            }
            double nearPos;
            if (!MaxInWindow(levelsDb, axisStartM, pitchM, calibration, P7StartM, P7EndM,
                    out nearPos))
            {
                failure = "P7 近端窗口内无峰";
                return null;
            }

            double spanRef = (anchorPos - nearPos) / calibration.AxisA;
            if (!(spanRef >= MinSpanRefM && spanRef <= MaxSpanRefM))
            {
                failure = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "跨距 {0:F3} m 超出 [{1:F1}, {2:F1}]", spanRef, MinSpanRefM, MaxSpanRefM);
                return null;
            }

            double endM = anchorPos - GuardM;
            double nearLimitM = nearPos + NearGuardM;
            double avail = endM - nearLimitM;
            double windowLengthM = WindowPoints * pitchM;
            double stepM = avail > windowLengthM
                ? (avail - windowLengthM) / (WindowsPerSegment - 1)
                : windowLengthM;

            var windows = new List<float[]>(WindowsPerSegment);
            for (int k = 0; k < WindowsPerSegment; k++)
            {
                double startM = endM - windowLengthM;
                if (startM < nearLimitM - 1e-6) break;
                if (startM < 0) break;

                int startIndex = (int)Math.Round((startM - axisStartM) / pitchM);
                if (startIndex < 0 || startIndex + WindowPoints > levelsDb.Length)
                {
                    failure = "窗口 " + k + " 越界";
                    break;
                }

                var raw = new double[WindowPoints];
                Array.Copy(levelsDb, startIndex, raw, 0, WindowPoints);
                RemoveSlowTrend(raw, MaWindow);
                float[] normalized = Normalize(raw);
                if (normalized == null)
                {
                    failure = "窗口 " + k + " 方差过小";
                    break;
                }
                windows.Add(normalized);
                endM -= stepM;
            }

            if (windows.Count < WindowsPerSegment)
            {
                if (failure == null)
                {
                    failure = "有效窗口 " + windows.Count + "/" + WindowsPerSegment;
                }
                return null;
            }
            return windows.ToArray();
        }

        /// <summary>
        /// 从原生轴电平提取 OUT 段 0% 不重叠的 2048 点窗（从末端向近端排列）。
        /// 与 4 滚动窗分开：本方法只服务 raw 模板线，返回 1~N 个窗，不做定长补齐。
        /// </summary>
        public static float[][] ExtractNoOverlap(double[] levelsDb, double axisStartM, double pitchM,
            YinXun2ReferenceCalibration calibration, out string failure)
        {
            if (levelsDb == null) throw new ArgumentNullException("levelsDb");
            if (calibration == null) throw new ArgumentNullException("calibration");
            if (!(pitchM > 0)) throw new ArgumentOutOfRangeException("pitchM");

            failure = null;
            if (levelsDb.Length < WindowPoints)
            {
                failure = "电平点数不足 " + WindowPoints + "（实际 " + levelsDb.Length + "）";
                return null;
            }

            double anchorPos;
            if (!MaxInWindow(levelsDb, axisStartM, pitchM, calibration, P8StartM, P8EndM,
                    out anchorPos))
            {
                failure = "P8 锚点窗口内无峰";
                return null;
            }
            double nearPos;
            if (!MaxInWindow(levelsDb, axisStartM, pitchM, calibration, P7StartM, P7EndM,
                    out nearPos))
            {
                failure = "P7 近端窗口内无峰";
                return null;
            }

            double spanRef = (anchorPos - nearPos) / calibration.AxisA;
            if (!(spanRef >= MinSpanRefM && spanRef <= MaxSpanRefM))
            {
                failure = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "跨距 {0:F3} m 超出 [{1:F1}, {2:F1}]", spanRef, MinSpanRefM, MaxSpanRefM);
                return null;
            }

            double endM = anchorPos - GuardM;
            double nearLimitM = nearPos + NearGuardM;
            double windowLengthM = WindowPoints * pitchM;

            var windows = new List<float[]>();
            while (true)
            {
                double startM = endM - windowLengthM;
                if (startM < nearLimitM - 1e-6 || startM < 0) break;

                int startIndex = (int)Math.Round((startM - axisStartM) / pitchM);
                if (startIndex < 0 || startIndex + WindowPoints > levelsDb.Length) break;

                var raw = new double[WindowPoints];
                Array.Copy(levelsDb, startIndex, raw, 0, WindowPoints);
                RemoveSlowTrend(raw, MaWindow);
                float[] normalized = Normalize(raw);
                if (normalized == null) break;

                windows.Add(normalized);
                // 0% 不重叠：下一窗紧贴当前窗起点。
                endM = startM;
            }

            if (windows.Count == 0)
            {
                failure = "有效 0% 窗口 0 个";
                return null;
            }
            return windows.ToArray();
        }

        static bool MaxInWindow(double[] levels, double axisStartM, double pitchM,
            YinXun2ReferenceCalibration calibration, double loRefM, double hiRefM,
            out double positionM)
        {
            double loNative = calibration.ToYinXunDistance(loRefM);
            double hiNative = calibration.ToYinXunDistance(hiRefM);
            int lo = Math.Max(0, (int)((loNative - axisStartM) / pitchM));
            int hi = Math.Min(levels.Length, (int)((hiNative - axisStartM) / pitchM));
            positionM = double.NaN;
            if (hi - lo < 3) return false;

            int best = lo;
            for (int i = lo + 1; i < hi; i++)
            {
                if (levels[i] > levels[best]) best = i;
            }
            positionM = axisStartM + best * pitchM;
            return true;
        }

        /// <summary>4 点滑动均值去慢趋势（边界复制），与 yx2_jumper_windows.remove_slow_trend 一致。</summary>
        static void RemoveSlowTrend(double[] values, int window)
        {
            int n = values.Length;
            int w = Math.Min(window, n / 4);
            if (w < 2) return;
            int left = w / 2;
            var smoothed = new double[n];
            for (int k = 0; k < n; k++)
            {
                double sum = 0;
                for (int j = 0; j < w; j++)
                {
                    int idx = k - left + j;
                    if (idx < 0) idx = 0;
                    else if (idx >= n) idx = n - 1;
                    sum += values[idx];
                }
                smoothed[k] = sum / w;
            }
            for (int k = 0; k < n; k++) values[k] -= smoothed[k];
        }

        static float[] Normalize(double[] values)
        {
            int n = values.Length;
            double mean = 0;
            for (int i = 0; i < n; i++) mean += values[i];
            mean /= n;
            double variance = 0;
            for (int i = 0; i < n; i++)
            {
                double d = values[i] - mean;
                variance += d * d;
            }
            variance /= n;
            double sd = Math.Sqrt(variance);
            if (!(sd > 1e-9)) return null;

            var output = new float[n];
            for (int i = 0; i < n; i++) output[i] = (float)((values[i] - mean) / sd);
            return output;
        }
    }
}
