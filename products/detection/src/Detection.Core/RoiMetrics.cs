using System;
using System.Collections.Generic;

namespace Detection.Core
{
    /// <summary>
    /// ROI 汇总口径（2026-11-28 用户裁定，2026-12-01 修订）：
    /// IL 段差法的段首/段尾各取 <c>endWindowPoints</c> 个点求均值（默认 100，可 0~100），
    /// 若窗口内检出相邻峰，则整体向内跳过该峰（含保护带）后再取均值，
    /// 避免把连接器反射平均进“段首电平”。避峰后干净区装不下取样点数时自动降级为 10 点；
    /// 干净区连 10 点都不足时 IL 返回 NaN（界面显示 -- dB），不做“带峰平均”的静默兜底。
    /// 取样点数 = 0 时 IL 返回 NaN，由上层改用厂商汇总结果。
    /// RL = 段内线性功率积分（不加距离权重）再转 dB。
    /// 输入电平已是产品显示参考系（已叠加显示偏移），因此输出可直接显示。
    /// </summary>
    public static class RoiMetrics
    {
        /// <summary>IL 段首/段尾平均窗口的默认点数。</summary>
        public const int DefaultEndWindowPoints = 100;

        /// <summary>取样点数的上限；0 表示改用厂商 SDK 汇总结果。</summary>
        public const int MaxEndWindowPoints = 100;

        /// <summary>避峰时在检出峰两侧额外留出的保护带（m），避免窗口边缘落在峰沿上。</summary>
        public const double PeakGuardM = 0.002;

        /// <summary>
        /// 避峰后干净区不足取样点数时的降级窗口（点）：干净区 ≥ 该值就按该点数计算，
        /// 更短才判本次 IL 不可用。
        /// </summary>
        public const int MinDegradedWindowPoints = 10;

        /// <summary>
        /// 按距离区间 [startM, endM] 计算 ROI 汇总；区间非法或数据不足时返回 NaN。
        /// <paramref name="powerPrefix"/> 为可选的线性功率前缀和（长度 = 点数 + 1），
        /// 传入时区间积分降为 O(1)，用于拖动时高频重算。
        /// <paramref name="peaks"/> 为当前帧已检出的峰（索引坐标）；传入时段首/段尾窗口会避开落在窗口内的峰。
        /// <paramref name="endWindowPoints"/> 为段首/段尾的取样点数；0 表示由调用方改用厂商汇总结果。
        /// </summary>
        public static void Compute(double[] levelsDb, double[] distanceM,
            double startM, double endM, out double ilDb, out double rlDb,
            double[] powerPrefix = null, IList<Lga50Peak> peaks = null,
            int endWindowPoints = DefaultEndWindowPoints)
        {
            ilDb = double.NaN;
            rlDb = double.NaN;
            if (levelsDb == null || distanceM == null) return;

            int count = Math.Min(levelsDb.Length, distanceM.Length);
            if (count < 2 || !(endM > startM)) return;

            int first = LowerBound(distanceM, count, startM);
            int last = UpperBound(distanceM, count, endM) - 1;
            if (first < 0) first = 0;
            if (last >= count) last = count - 1;
            if (last - first < 1) return;

            int span = last - first + 1;
            double pitch = (distanceM[last] - distanceM[first]) / (span - 1);
            int window = endWindowPoints;
            if (window > 0)
            {
                if (window > MaxEndWindowPoints) window = MaxEndWindowPoints;
                if (window > span / 2) window = span / 2;
                if (window < 1) window = 1;
            }

            // window = 0：取样点数关闭，IL 交由上层使用厂商汇总结果，本函数只算 RL。
            if (window > 0)
            {
                int guard = pitch > 0 ? (int)Math.Round(PeakGuardM / pitch) : 0;
                if (guard < 0) guard = 0;

                int mid = first + (span - 1) / 2;

                int headFrom;
                int headTo;
                int tailFrom;
                int tailTo;
                if (TryHeadWindow(count, peaks, first, mid, window, guard,
                        out headFrom, out headTo)
                    && TryTailWindow(count, peaks, mid, last, window, guard,
                        out tailFrom, out tailTo))
                {
                    double startDb = Average(levelsDb, headFrom, headTo);
                    double endDb = Average(levelsDb, tailFrom, tailTo);
                    if (!double.IsNaN(startDb) && !double.IsNaN(endDb)) ilDb = startDb - endDb;
                }
            }

            double sum;
            if (powerPrefix != null && powerPrefix.Length > last + 1)
            {
                sum = powerPrefix[last + 1] - powerPrefix[first];
            }
            else
            {
                sum = 0.0;
                for (int i = first; i <= last; i++)
                {
                    double level = levelsDb[i];
                    if (double.IsNaN(level) || double.IsInfinity(level)) continue;
                    sum += Math.Pow(10.0, level / 10.0);
                }
            }
            rlDb = sum > 0.0 ? 10.0 * Math.Log10(sum) : double.NaN;
        }

        /// <summary>构造线性功率前缀和（长度 = 点数 + 1），非有限电平按 0 计。</summary>
        public static double[] BuildPowerPrefix(double[] levelsDb)
        {
            if (levelsDb == null) return null;
            var prefix = new double[levelsDb.Length + 1];
            double acc = 0.0;
            for (int i = 0; i < levelsDb.Length; i++)
            {
                double level = levelsDb[i];
                if (!double.IsNaN(level) && !double.IsInfinity(level))
                {
                    acc += Math.Pow(10.0, level / 10.0);
                }
                prefix[i + 1] = acc;
            }
            return prefix;
        }

        /// <summary>
        /// 段首窗口：从 ROI 起点向内取 window 点；与检出峰相交时整体向内移到峰的右侧。
        /// 剩余干净区装不下 window 时自动降级：≥10 点按 10 点取均值，更短返回 false（IL 不可用）。
        /// </summary>
        static bool TryHeadWindow(int count, IList<Lga50Peak> peaks,
            int first, int mid, int window, int guard, out int from, out int to)
        {
            int desired = window;
            int floor = Math.Min(window, MinDegradedWindowPoints);
            from = first;
            to = from - 1;

            // 每轮至少跳过 1 个峰，轮数上限取峰数 + 1 即可终止。
            int maxIter = peaks == null ? 1 : peaks.Count + 1;
            for (int iter = 0; iter < maxIter; iter++)
            {
                int available = mid - from + 1;
                if (available < floor) return false;
                if (window > available) window = floor;
                to = from + window - 1;

                if (peaks == null || peaks.Count == 0) return true;

                int overlapEnd = -1;
                for (int i = 0; i < peaks.Count; i++)
                {
                    int peakStart;
                    int peakEnd;
                    Footprint(peaks[i], count, guard, out peakStart, out peakEnd);
                    if (peakEnd < from || peakStart > to) continue;
                    if (peakEnd > overlapEnd) overlapEnd = peakEnd;
                }
                if (overlapEnd < 0) return true;

                from = overlapEnd + 1;
                if (from > mid) return false;
                int nextAvailable = mid - from + 1;
                if (nextAvailable < floor) return false;
                window = nextAvailable >= desired ? desired : floor;
            }
            return false;
        }

        /// <summary>
        /// 段尾窗口：从 ROI 终点向内取 window 点；与检出峰相交时整体向内移到峰的左侧。
        /// 剩余干净区装不下 window 时自动降级：≥10 点按 10 点取均值，更短返回 false（IL 不可用）。
        /// </summary>
        static bool TryTailWindow(int count, IList<Lga50Peak> peaks,
            int mid, int last, int window, int guard, out int from, out int to)
        {
            int desired = window;
            int floor = Math.Min(window, MinDegradedWindowPoints);
            to = last;
            from = to + 1;

            int maxIter = peaks == null ? 1 : peaks.Count + 1;
            for (int iter = 0; iter < maxIter; iter++)
            {
                int available = to - mid + 1;
                if (available < floor) return false;
                if (window > available) window = floor;
                from = to - window + 1;

                if (peaks == null || peaks.Count == 0) return true;

                int overlapStart = int.MaxValue;
                for (int i = 0; i < peaks.Count; i++)
                {
                    int peakStart;
                    int peakEnd;
                    Footprint(peaks[i], count, guard, out peakStart, out peakEnd);
                    if (peakEnd < from || peakStart > to) continue;
                    if (peakStart < overlapStart) overlapStart = peakStart;
                }
                if (overlapStart == int.MaxValue) return true;

                to = overlapStart - 1;
                if (to < mid) return false;
                int nextAvailable = to - mid + 1;
                if (nextAvailable < floor) return false;
                window = nextAvailable >= desired ? desired : floor;
            }
            return false;
        }

        /// <summary>峰在电平数组中的覆盖范围：检出段宽度 + 两侧保护带，按数组边界裁剪。</summary>
        static void Footprint(Lga50Peak peak, int count, int guard, out int start, out int end)
        {
            double half = (peak.Width - 1) / 2.0;
            start = (int)Math.Floor(peak.Centroid - half) - guard;
            end = (int)Math.Ceiling(peak.Centroid + half) + guard;
            if (start < 0) start = 0;
            if (end >= count) end = count - 1;
        }

        /// <summary>区间 [from, to] 的电平均值（dB）；非有限值跳过，全部非法返回 NaN。</summary>
        static double Average(double[] levelsDb, int from, int to)
        {
            double sum = 0.0;
            int count = 0;
            for (int i = from; i <= to; i++)
            {
                double level = levelsDb[i];
                if (double.IsNaN(level) || double.IsInfinity(level)) continue;
                sum += level;
                count++;
            }
            return count > 0 ? sum / count : double.NaN;
        }

        /// <summary>第一个 distance ≥ value 的下标；全部小于时返回 count。</summary>
        static int LowerBound(double[] distanceM, int count, double value)
        {
            int low = 0;
            int high = count;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (distanceM[mid] < value) low = mid + 1;
                else high = mid;
            }
            return low;
        }

        /// <summary>第一个 distance &gt; value 的下标；全部不大于时返回 count。</summary>
        static int UpperBound(double[] distanceM, int count, double value)
        {
            int low = 0;
            int high = count;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (distanceM[mid] <= value) low = mid + 1;
                else high = mid;
            }
            return low;
        }
    }
}
