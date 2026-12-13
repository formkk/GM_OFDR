using System;
using System.Globalization;

namespace GmixGe.Core
{
    /// <summary>
    /// 距离轴完整性校验（2026-11-28）：厂商必须按空间平均 m 返回固定点数与固定步距。
    /// 平板现场出现过“按实收样本数折算距离轴”的帧——整条谱等比缩放，n&gt;1 平均后表现为错位副本；
    /// 这类帧必须拒收，不得进入显示、导出或判定。
    /// </summary>
    public static class CurveAxis
    {
        /// <summary>
        /// 校验距离轴：点数等于 <paramref name="expectedCount"/>，且步距与
        /// <paramref name="expectedPitchM"/> 的相对误差不超过 <paramref name="relativeTolerance"/>。
        /// </summary>
        public static bool TryValidate(double[] distanceM, int expectedCount, double expectedPitchM,
            double relativeTolerance, out string error)
        {
            error = null;
            if (distanceM == null || distanceM.Length < 2)
            {
                error = "距离轴缺失或点数不足，该帧已丢弃";
                return false;
            }

            if (distanceM.Length != expectedCount)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "距离轴点数异常：{0}（应为 {1}），该帧已丢弃", distanceM.Length, expectedCount);
                return false;
            }

            double step = (distanceM[distanceM.Length - 1] - distanceM[0]) / (distanceM.Length - 1);
            if (double.IsNaN(step) || double.IsInfinity(step) || step <= 0.0)
            {
                error = "距离轴步距非法，该帧已丢弃";
                return false;
            }

            double tolerance = Math.Abs(expectedPitchM) * relativeTolerance;
            if (Math.Abs(step - expectedPitchM) > tolerance)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "距离轴步距异常：{0:F9} m（应为 {1:F9} m），该帧已丢弃", step, expectedPitchM);
                return false;
            }

            return true;
        }
    }
}
