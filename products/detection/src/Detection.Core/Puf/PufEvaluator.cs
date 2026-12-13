using System;
using System.Collections.Generic;
using System.Globalization;

namespace Detection.Core.Puf
{
    /// <summary>一个 OUT 口的 PUF 结论。</summary>
    public sealed class PufOutResult
    {
        public int OutPort;

        /// <summary>"相符" / "与 OUTn 互换" / "未注册跳线" / "不可判定（原因）"。</summary>
        public string State;

        /// <summary>身份、分数与阈值，作为单元格 ToolTip。</summary>
        public string Detail;

        /// <summary>是否得到明确三态结论（不可判定时为 false）。</summary>
        public bool Determined;

        public int BestIndex = -1;
        public double BestScore = double.NaN;
    }

    /// <summary>
    /// 跳线 PUF 判定：每路由 4 窗 → 嵌入 → 对 8 个原型余弦 → 每身份 4 窗中位数 →
    /// 同一 OUT 的多条 IN 路由逐身份中位数 → 最佳身份 → 三态。纯计算，无 IO。
    /// </summary>
    public sealed class PufEvaluator
    {
        /// <summary>参与判定的最少有效 IN 路由数。</summary>
        public const int MinRoutes = 4;

        readonly PufModel _model;
        readonly PufEncoder _encoder;

        public PufEvaluator(PufModel model, PufEncoder encoder)
        {
            if (model == null) throw new ArgumentNullException("model");
            if (encoder == null) throw new ArgumentNullException("encoder");
            if (model.Anchors.Windows <= 0) throw new ArgumentException("PUF 模型窗口数非法");
            _model = model;
            _encoder = encoder;
        }

        public PufModel Model
        {
            get { return _model; }
        }

        /// <summary>单路由：每身份取 4 窗余弦的中位数。</summary>
        public double[] ScoreRoute(float[][] windows)
        {
            if (windows == null) throw new ArgumentNullException("windows");
            if (windows.Length != _model.Anchors.Windows)
                throw new ArgumentException("PUF 路由窗口数 " + windows.Length
                    + "，期望 " + _model.Anchors.Windows);

            int identityCount = _model.Prototypes.Length;
            var embeddings = new float[windows.Length][];
            for (int w = 0; w < windows.Length; w++) embeddings[w] = _encoder.Encode(windows[w]);

            var scores = new double[identityCount];
            var windowScores = new double[windows.Length];
            for (int id = 0; id < identityCount; id++)
            {
                for (int w = 0; w < windows.Length; w++)
                {
                    windowScores[w] = Cosine(embeddings[w], _model.Prototypes[id]);
                }
                scores[id] = Median(windowScores);
            }
            return scores;
        }

        /// <summary>同一 OUT 的多条 IN 路由判定。</summary>
        public PufOutResult Evaluate(int outPort, IList<float[][]> routes)
        {
            var result = new PufOutResult { OutPort = outPort };
            int count = routes == null ? 0 : routes.Count;
            if (count < MinRoutes)
            {
                result.Determined = false;
                result.State = "不可判定（有效路由 " + count + "/" + MinRoutes + "）";
                result.Detail = result.State;
                return result;
            }

            int identityCount = _model.Prototypes.Length;
            var perIdentity = new double[count][];
            for (int r = 0; r < count; r++) perIdentity[r] = ScoreRoute(routes[r]);

            var merged = new double[identityCount];
            for (int id = 0; id < identityCount; id++)
            {
                var values = new double[count];
                for (int r = 0; r < count; r++) values[r] = perIdentity[r][id];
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
                "身份 {0} · 分数 {1:F4} · θ={2:F4} · 有效路由 {3} 条",
                identity, bestScore, _model.Threshold, count);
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

        /// <summary>两个 L2 归一化向量的余弦（点积）。</summary>
        static double Cosine(float[] a, float[] b)
        {
            double sum = 0;
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++) sum += a[i] * (double)b[i];
            if (sum > 1.0) return 1.0;
            if (sum < -1.0) return -1.0;
            return sum;
        }

        /// <summary>与 numpy.median 一致：偶数个取中间两值均值。</summary>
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
