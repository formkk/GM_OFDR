using System;
using System.Globalization;

namespace GmixGe.Core
{
    /// <summary>
    /// 帧间峰位一致性校验（2026-11-30）：平板丢样本时厂商会按实收样本重建整条谱，
    /// 距离轴仍是标准轴（<see cref="CurveAxis"/> 拦不住），但峰位会按 0.93~1.0 的比例整体收缩，
    /// 或在高电平峰旁叠出等比缩放的副本。这类帧只能通过与上一“好帧”的峰位比对识别。
    /// 纯函数：输入两组峰位/电平，输出不可信原因；无 IO、无状态。
    /// </summary>
    public static class FrameConsistency
    {
        /// <summary>主峰位置相对偏差上限：超过即判该帧为等比缩放帧。</summary>
        public const double MaxMainPeakDeviationRatio = 0.002;

        /// <summary>副本识别比例下界：错位副本位于原峰 0.93~0.9995 倍位置。</summary>
        public const double MinCopyRatio = 0.93;

        /// <summary>副本识别比例上界；再靠近原峰就被视为同一峰。</summary>
        public const double MaxCopyRatio = 0.9995;

        /// <summary>副本与母峰的电平差上限（dB）：更弱的新峰视为正常反射，不判副本。</summary>
        public const double CopyLevelToleranceDb = 8.0;

        /// <summary>低于该距离的峰不参与比对（内部参考段与近端残余）。</summary>
        public const double MinComparePositionM = 1.0;

        /// <summary>峰位匹配容差：max(10 mm, 位置的 0.2%)。</summary>
        public static double MatchToleranceM(double positionM)
        {
            double tolerance = Math.Abs(positionM) * MaxMainPeakDeviationRatio;
            return tolerance > 0.010 ? tolerance : 0.010;
        }

        /// <summary>
        /// 比对当前帧与参考帧（上一好帧）的峰。峰位、电平按峰序号一一对应，均为原生距离（m）。
        /// 返回 null 表示通过；否则返回可读的丢弃原因。
        /// </summary>
        public static string Check(double[] referencePositionsM, double[] referenceLevelsDb,
            double[] positionsM, double[] levelsDb)
        {
            if (referencePositionsM == null || referenceLevelsDb == null
                || positionsM == null || levelsDb == null)
            {
                return null;
            }
            if (referencePositionsM.Length == 0 || positionsM.Length == 0) return null;
            if (referenceLevelsDb.Length != referencePositionsM.Length
                || levelsDb.Length != positionsM.Length)
            {
                return null;
            }

            string mainError = CheckMainPeak(referencePositionsM, referenceLevelsDb, positionsM, levelsDb);
            if (mainError != null) return mainError;

            return CheckCopies(referencePositionsM, referenceLevelsDb, positionsM, levelsDb);
        }

        /// <summary>最强峰位置整体偏移：整条谱被等比缩放时，主峰按同一比例移动。</summary>
        static string CheckMainPeak(double[] referencePositionsM, double[] referenceLevelsDb,
            double[] positionsM, double[] levelsDb)
        {
            int referenceMain = IndexOfStrongest(referenceLevelsDb);
            int currentMain = IndexOfStrongest(levelsDb);
            double referencePositionM = referencePositionsM[referenceMain];
            double currentPositionM = positionsM[currentMain];
            if (referencePositionM < MinComparePositionM || currentPositionM < MinComparePositionM)
            {
                return null;
            }

            double deviation = Math.Abs(currentPositionM - referencePositionM) / referencePositionM;
            if (deviation <= MaxMainPeakDeviationRatio) return null;

            return string.Format(CultureInfo.InvariantCulture,
                "主峰位置 {0:F4} m 与上一好帧 {1:F4} m 偏差 {2:P2}（上限 {3:P1}），疑似样本重建帧，该帧已丢弃",
                currentPositionM, referencePositionM, deviation, MaxMainPeakDeviationRatio);
        }

        /// <summary>原峰未被移动、但在其 0.93~0.9995 倍位置多出一个相近电平的峰：错位副本。</summary>
        static string CheckCopies(double[] referencePositionsM, double[] referenceLevelsDb,
            double[] positionsM, double[] levelsDb)
        {
            for (int i = 0; i < positionsM.Length; i++)
            {
                double positionM = positionsM[i];
                if (positionM < MinComparePositionM) continue;

                int matched = -1;
                for (int r = 0; r < referencePositionsM.Length; r++)
                {
                    if (Math.Abs(positionM - referencePositionsM[r]) <= MatchToleranceM(referencePositionsM[r]))
                    {
                        matched = r;
                        break;
                    }
                }
                if (matched >= 0) continue;

                for (int r = 0; r < referencePositionsM.Length; r++)
                {
                    double referencePositionM = referencePositionsM[r];
                    if (referencePositionM < MinComparePositionM) continue;

                    double ratio = positionM / referencePositionM;
                    if (ratio < MinCopyRatio || ratio > MaxCopyRatio) continue;
                    if (Math.Abs(levelsDb[i] - referenceLevelsDb[r]) > CopyLevelToleranceDb) continue;

                    return string.Format(CultureInfo.InvariantCulture,
                        "峰位 {0:F4} m 是参考峰 {1:F4} m 的 {2:P2} 倍副本（电平差 {3:F1} dB），疑似样本重建帧，该帧已丢弃",
                        positionM, referencePositionM, ratio, levelsDb[i] - referenceLevelsDb[r]);
                }
            }

            return null;
        }

        static int IndexOfStrongest(double[] levelsDb)
        {
            int index = 0;
            for (int i = 1; i < levelsDb.Length; i++)
            {
                if (levelsDb[i] > levelsDb[index]) index = i;
            }
            return index;
        }
    }
}
