using System;
using System.Collections.Generic;

namespace Detection.Core
{
    /// <summary>
    /// OCS 指标表的 IL 段差法口径（2026-12-05 用户裁定）：
    /// 三段沿用现有 8 峰分段（IN=A→BB、DUT=A→D、OUT=CC→D），
    /// 每段用段首/段尾各 k 点均值之差（避峰保护），DUT 保留往返 /2。
    /// RL、光程/链路长度仍由 <see cref="Lga50Metrics"/> 计算，本类只覆盖 IL。
    /// </summary>
    public static class OcsSegmentMetrics
    {
        /// <summary>段首/段尾取样点数上限，与 GE 一致。</summary>
        public const int MaxEndWindowPoints = 100;

        /// <summary>
        /// 基于已检出的 8 峰，用段差法覆盖三段 IL；峰数不足或任一段不可计算时返回 false。
        /// </summary>
        public static bool TryComputeIl(double[] levelsDb, int inChannel, int outChannel,
            Lga50MetricsConfig config, IList<Lga50Peak> peaks, int endWindowPoints,
            out double ilIn, out double ilDut, out double ilOut)
        {
            ilIn = double.NaN;
            ilDut = double.NaN;
            ilOut = double.NaN;
            if (levelsDb == null || config == null) return false;
            if (peaks == null || peaks.Count != 8) return false;
            if (endWindowPoints <= 0) return false;
            if (endWindowPoints > MaxEndWindowPoints) endWindowPoints = MaxEndWindowPoints;

            int count = levelsDb.Length;
            if (count < 4) return false;

            double a = config.RowOfMeters(config.MarkAM);
            double d = config.RowOfMeters(config.MarkDM);
            double bb = (peaks[3].Centroid + peaks[4].Centroid) / 2.0;
            double cc = (peaks[5].Centroid + peaks[6].Centroid) / 2.0;
            if (a < 0 || d > count - 1 || !(a < d) || bb < a || bb > d || cc < a || cc > d)
                return false;

            double pitch = config.MetersPerRow;
            if (!(pitch > 0) || double.IsNaN(pitch) || double.IsInfinity(pitch)) return false;

            var distanceM = new double[count];
            for (int i = 0; i < count; i++) distanceM[i] = i * pitch;

            double segIl;
            if (!TrySegment(levelsDb, distanceM, a * pitch, bb * pitch, peaks, endWindowPoints, out segIl))
                return false;
            ilIn = segIl + ConfigAt(config.SrbByIn, inChannel, "SrbByIn");

            if (!TrySegment(levelsDb, distanceM, a * pitch, d * pitch, peaks, endWindowPoints, out segIl))
                return false;
            ilDut = segIl / 2.0 + config.SroBase
                + ConfigAt(config.SriByIn, inChannel, "SriByIn")
                + ConfigAt(config.SroByOut, outChannel, "SroByOut");

            if (!TrySegment(levelsDb, distanceM, cc * pitch, d * pitch, peaks, endWindowPoints, out segIl))
                return false;
            ilOut = segIl + ConfigAt(config.SrcByOut, outChannel, "SrcByOut");
            return true;
        }

        static bool TrySegment(double[] levelsDb, double[] distanceM, double startM, double endM,
            IList<Lga50Peak> peaks, int endWindowPoints, out double ilDb)
        {
            RoiMetrics.Compute(levelsDb, distanceM, startM, endM,
                out ilDb, out _, null, peaks, endWindowPoints);
            return !double.IsNaN(ilDb) && !double.IsInfinity(ilDb);
        }

        static double ConfigAt(double[] values, int channel, string name)
        {
            if (values == null) return 0.0;
            if (values.Length != 8)
                throw new InvalidOperationException(name + " 长度必须为 8");
            return values[channel - 1];
        }
    }
}
