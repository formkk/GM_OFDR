using System;

namespace Detection.Core.Puf
{
    /// <summary>
    /// 跳线 PUF 编码器：Conv1d(k=9, s=2, p=4) + GELU ×4 → 全局平均池化 → FC → L2。
    /// 纯 float32 计算，输出 64 维单位向量；不做 IO。
    /// </summary>
    public sealed class PufEncoder
    {
        readonly PufConvLayer[] _conv;
        readonly PufFcLayer _fc;
        readonly int _inputPoints;
        readonly int _dim;

        public PufEncoder(PufModel model)
        {
            if (model == null) throw new ArgumentNullException("model");
            _conv = model.ConvLayers;
            _fc = model.Fc;
            _inputPoints = model.InputPoints;
            _dim = model.Dim;
            if (_fc.InFeatures != _conv[_conv.Length - 1].OutChannels)
                throw new ArgumentException("PUF 模型 fc 输入维度与最后一层卷积不一致");
        }

        public int Dim
        {
            get { return _dim; }
        }

        public int InputPoints
        {
            get { return _inputPoints; }
        }

        /// <summary>输入单窗（2048 点、已去趋势/零均值/单位方差），输出 L2 归一化的 64 维嵌入。</summary>
        public float[] Encode(float[] input)
        {
            if (input == null) throw new ArgumentNullException("input");
            if (input.Length != _inputPoints)
                throw new ArgumentException("PUF 输入点数 " + input.Length + "，期望 " + _inputPoints);
            return Encode(input, 0, _inputPoints);
        }

        /// <summary>从大数组的指定偏移取一个窗口编码，避免调用方复制。</summary>
        public float[] Encode(float[] input, int offset, int length)
        {
            if (input == null) throw new ArgumentNullException("input");
            if (length != _inputPoints)
                throw new ArgumentException("PUF 输入点数 " + length + "，期望 " + _inputPoints);
            if (offset < 0 || offset + length > input.Length)
                throw new ArgumentOutOfRangeException("offset");

            int channels = 1;
            int points = _inputPoints;
            float[] current = new float[length];
            Array.Copy(input, offset, current, 0, length);

            for (int layerIndex = 0; layerIndex < _conv.Length; layerIndex++)
            {
                PufConvLayer layer = _conv[layerIndex];
                if (layer.InChannels != channels)
                    throw new InvalidOperationException("PUF 卷积层 " + layerIndex + " 输入通道不匹配");
                int outPoints = ConvOutputLength(points, layer.Kernel, 2, 4);
                var next = new float[layer.OutChannels * outPoints];
                for (int o = 0; o < layer.OutChannels; o++)
                {
                    int outBase = o * outPoints;
                    for (int t = 0; t < outPoints; t++)
                    {
                        float sum = layer.Bias[o];
                        int center = t * 2 - 4;
                        for (int i = 0; i < layer.InChannels; i++)
                        {
                            int inBase = i * points;
                            for (int k = 0; k < layer.Kernel; k++)
                            {
                                int p = center + k;
                                if (p < 0 || p >= points) continue;
                                sum += layer[o, i, k] * current[inBase + p];
                            }
                        }
                        next[outBase + t] = Gelu(sum);
                    }
                }
                current = next;
                channels = layer.OutChannels;
                points = outPoints;
            }

            if (channels != _fc.InFeatures)
                throw new InvalidOperationException("PUF 卷积输出通道与 FC 输入不一致");

            // 全局平均池化：每通道对时间维取均值
            var pooled = new float[channels];
            for (int c = 0; c < channels; c++)
            {
                double sum = 0;
                int baseIndex = c * points;
                for (int t = 0; t < points; t++) sum += current[baseIndex + t];
                pooled[c] = (float)(sum / points);
            }

            var output = new float[_dim];
            double norm = 0;
            for (int o = 0; o < _dim; o++)
            {
                double sum = _fc.Bias[o];
                for (int i = 0; i < _fc.InFeatures; i++) sum += _fc[o, i] * (double)pooled[i];
                output[o] = (float)sum;
                norm += sum * sum;
            }

            double normLength = Math.Sqrt(norm);
            if (!(normLength > 1e-12)) return output;
            for (int o = 0; o < _dim; o++) output[o] = (float)(output[o] / normLength);
            return output;
        }

        static int ConvOutputLength(int length, int kernel, int stride, int padding)
        {
            return (length + 2 * padding - kernel) / stride + 1;
        }

        /// <summary>精确 GELU：0.5x(1+erf(x/√2))。</summary>
        static float Gelu(float x)
        {
            return (float)(0.5 * x * (1.0 + Erf(x / Math.Sqrt(2.0))));
        }

        /// <summary>
        /// erf 近似（Abramowitz &amp; Stegun 7.1.26），最大绝对误差约 1.5e-7，满足 1e-6 要求。
        /// </summary>
        static double Erf(double x)
        {
            const double p = 0.3275911;
            const double a1 = 0.254829592;
            const double a2 = -0.284496736;
            const double a3 = 1.421413741;
            const double a4 = -1.453152027;
            const double a5 = 1.061405429;

            double sign = x < 0 ? -1.0 : 1.0;
            double abs = Math.Abs(x);
            double t = 1.0 / (1.0 + p * abs);
            double poly = (((((a5 * t + a4) * t) + a3) * t + a2) * t + a1) * t;
            double result = 1.0 - poly * Math.Exp(-abs * abs);
            return sign * result;
        }
    }
}
