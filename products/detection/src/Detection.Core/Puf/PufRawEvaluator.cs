using System;
using System.Collections.Generic;
using System.Globalization;

namespace Detection.Core.Puf
{
    /// <summary>
    /// raw patch 判决：每路由 0% 窗 → 8×256 patch（逐 patch 零均值/单位方差）→
    /// 跨窗平均 → 对 8 个身份逐 patch 余弦 → 8 个 patch 中位数 →
    /// 同一 OUT 的多条 IN 路由逐身份中位数 → 最佳身份 → 三态。纯计算，无 IO。
    /// </summary>
    public sealed class PufRawEvaluator
    {
        /// <summary>参与判定的最少有效 IN 路由数。</summary>
        public const int MinRoutes = 4;

        /// <summary>每路由最少有效 0% 窗数；不足判不可判定。</summary>
        public const int MinWindowsPerRoute = 4;

        /// <summary>每路由最少有效帧数；产品要求 N=4~8 帧。</summary>
        public const int MinFramesPerRoute = 4;

        readonly PufRawModel _model;

        public PufRawEvaluator(PufRawModel model)
        {
            if (model == null) throw new ArgumentNullException("model");
            if (model.Anchors == null) throw new ArgumentException("raw PUF 模型缺少 anchors");
            _model = model;
        }

        public PufRawModel Model
        {
            get { return _model; }
        }

        /// <summary>单路由：使用全局原型打分（v1 兼容）。</summary>
        public double[] ScoreRoute(float[][] windows)
        {
            return ScoreRoute(windows, null);
        }

        /// <summary>
        /// 单路由：按条件键逐身份选择条件原型；未命中身份回退全局原型。
        /// conditionKey 为空或不存在时全部走全局原型。
        /// </summary>
        public double[] ScoreRoute(float[][] windows, string conditionKey)
        {
            if (windows == null) throw new ArgumentNullException("windows");
            if (windows.Length < MinWindowsPerRoute) return null;

            int patches = _model.Patches;
            int patchPoints = _model.PatchPoints;
            int inputPoints = _model.InputPoints;
            var sums = new double[patches][];
            for (int p = 0; p < patches; p++) sums[p] = new double[patchPoints];

            int used = 0;
            for (int w = 0; w < windows.Length; w++)
            {
                float[] window = windows[w];
                if (window == null || window.Length != inputPoints) continue;

                var temp = new double[patches][];
                bool flat = false;
                for (int p = 0; p < patches; p++)
                {
                    int offset = p * patchPoints;
                    double mean = 0;
                    for (int i = 0; i < patchPoints; i++) mean += window[offset + i];
                    mean /= patchPoints;

                    double variance = 0;
                    for (int i = 0; i < patchPoints; i++)
                    {
                        double d = window[offset + i] - mean;
                        variance += d * d;
                    }
                    variance /= patchPoints;
                    double sd = Math.Sqrt(variance);
                    if (!(sd > 1e-9))
                    {
                        flat = true;
                        break;
                    }

                    var norm = new double[patchPoints];
                    for (int i = 0; i < patchPoints; i++)
                        norm[i] = (window[offset + i] - mean) / sd;
                    temp[p] = norm;
                }
                if (flat) continue;

                for (int p = 0; p < patches; p++)
                {
                    for (int i = 0; i < patchPoints; i++) sums[p][i] += temp[p][i];
                }
                used++;
            }

            if (used < MinWindowsPerRoute) return null;

            var means = new double[patches][];
            for (int p = 0; p < patches; p++)
            {
                var mean = new double[patchPoints];
                double norm = 0;
                for (int i = 0; i < patchPoints; i++)
                {
                    mean[i] = sums[p][i] / used;
                    norm += mean[i] * mean[i];
                }
                norm = Math.Sqrt(norm);
                if (!(norm > 1e-12))
                {
                    means[p] = null;
                    continue;
                }
                for (int i = 0; i < patchPoints; i++) mean[i] /= norm;
                means[p] = mean;
            }

            int identityCount = _model.Ids.Length;
            var scores = new double[identityCount];
            var values = new double[patches];
            for (int id = 0; id < identityCount; id++)
            {
                float[] prototype = _model.Prototypes[id];
                float[] conditioned;
                if (_model.TryGetConditionPrototype(conditionKey, _model.Ids[id], out conditioned))
                    prototype = conditioned;

                for (int p = 0; p < patches; p++)
                {
                    values[p] = means[p] == null
                        ? -1.0
                        : Dot(means[p], prototype, p * patchPoints);
                }
                scores[id] = Median(values);
            }
            return scores;
        }

        /// <summary>同一 OUT 的多条 IN 路由判定（全局原型）。</summary>
        public PufOutResult Evaluate(int outPort, IList<float[][]> routes)
        {
            return Evaluate(outPort, routes, null);
        }

        /// <summary>
        /// 同一 OUT 的多条 IN 路由判定；conditionKeys 与 routes 对齐，
        /// 允许各路由使用不同条件键（如 in:1~in:8）。
        /// </summary>
        public PufOutResult Evaluate(int outPort, IList<float[][]> routes, IList<string> conditionKeys)
        {
            if (conditionKeys != null && routes != null && conditionKeys.Count != routes.Count)
                throw new ArgumentException("conditionKeys 与 routes 数量不一致");

            var result = new PufOutResult { OutPort = outPort };
            int count = routes == null ? 0 : routes.Count;
            if (count < MinRoutes)
            {
                result.Determined = false;
                result.State = "不可判定（有效路由 " + count + "/" + MinRoutes + "）";
                result.Detail = result.State;
                return result;
            }

            var perRoute = new List<double[]>(count);
            for (int r = 0; r < count; r++)
            {
                if (routes[r] == null) continue;
                string conditionKey = conditionKeys == null ? null : conditionKeys[r];
                double[] scores = ScoreRoute(routes[r], conditionKey);
                if (scores != null) perRoute.Add(scores);
            }
            if (perRoute.Count < MinRoutes)
            {
                result.Determined = false;
                result.State = "不可判定（有效路由 " + perRoute.Count + "/" + MinRoutes + "）";
                result.Detail = result.State;
                return result;
            }

            int identityCount = _model.Ids.Length;
            var merged = new double[identityCount];
            var values = new double[perRoute.Count];
            for (int id = 0; id < identityCount; id++)
            {
                for (int r = 0; r < perRoute.Count; r++) values[r] = perRoute[r][id];
                merged[id] = Median(values);
            }

            int best = 0;
            for (int id = 1; id < identityCount; id++)
            {
                if (merged[id] > merged[best]) best = id;
            }

            double bestScore = merged[best];
            result.BestIndex = best;
            result.BestScore = bestScore;
            result.Determined = true;

            string identity = _model.Ids[best];
            if (bestScore < _model.Threshold)
            {
                result.State = "未注册跳线";
            }
            else
            {
                int homePort = ParseHomePort(identity);
                if (homePort == outPort)
                {
                    result.State = "相符";
                }
                else if (homePort > 0)
                {
                    result.State = "与 OUT" + homePort + " 互换";
                }
                else
                {
                    result.State = "未注册跳线";
                }
            }

            result.Detail = string.Format(CultureInfo.InvariantCulture,
                "身份 {0} · 分数 {1:F4} · θ={2:F4} · 有效路由 {3} 条 · raw patch",
                identity, bestScore, _model.Threshold, perRoute.Count);
            return result;
        }

        static int ParseHomePort(string identity)
        {
            if (string.IsNullOrEmpty(identity)) return -1;
            int dash = identity.LastIndexOf('-');
            int port;
            if (dash >= 0 && int.TryParse(identity.Substring(dash + 1), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out port))
            {
                return port;
            }
            return -1;
        }

        static double Dot(double[] a, float[] b, int offset)
        {
            double sum = 0;
            for (int i = 0; i < a.Length; i++) sum += a[i] * (double)b[offset + i];
            if (sum > 1.0) return 1.0;
            if (sum < -1.0) return -1.0;
            return sum;
        }

        static double Median(double[] values)
        {
            var copy = (double[])values.Clone();
            Array.Sort(copy);
            int n = copy.Length;
            if (n == 0) return double.NaN;
            if (n % 2 == 1) return copy[n / 2];
            return (copy[n / 2 - 1] + copy[n / 2]) / 2.0;
        }
    }
}
