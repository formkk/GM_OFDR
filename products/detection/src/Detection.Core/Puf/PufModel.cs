using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace Detection.Core.Puf
{
    /// <summary>一层 Conv1d 的权重：weight[out][in][k]（按 torch 连续布局展开）+ bias[out]。</summary>
    public sealed class PufConvLayer
    {
        public int OutChannels;
        public int InChannels;
        public int Kernel;
        public float[] Weight;
        public float[] Bias;

        public float this[int outChannel, int inChannel, int tap]
        {
            get { return Weight[(outChannel * InChannels + inChannel) * Kernel + tap]; }
        }
    }

    /// <summary>Linear 层权重：weight[out][in] + bias[out]。</summary>
    public sealed class PufFcLayer
    {
        public int OutFeatures;
        public int InFeatures;
        public float[] Weight;
        public float[] Bias;

        public float this[int outIndex, int inIndex]
        {
            get { return Weight[outIndex * InFeatures + inIndex]; }
        }
    }

    /// <summary>窗口定义（参考系米）：P8 锚点、P7 近端、末端后撤与窗口数。</summary>
    public sealed class PufAnchors
    {
        public double P8StartM;
        public double P8EndM;
        public double P7StartM;
        public double P7EndM;
        public double GuardM;
        public double NearGuardM;
        public int Windows;
        public int Points;
    }

    /// <summary>
    /// 跳线 PUF 模型（puf_apc_v1.json）：4 层 Conv1d + FC + 8 个原型 + 阈值。
    /// 只做文件读取与 base64 解码，推理见 <see cref="PufEncoder"/>。
    /// </summary>
    public sealed class PufModel
    {
        public string Version { get; private set; }
        public string Created { get; private set; }
        public int InputPoints { get; private set; }
        public int Dim { get; private set; }
        public double Threshold { get; private set; }
        public string[] Ids { get; private set; }
        public PufAnchors Anchors { get; private set; }
        public PufConvLayer[] ConvLayers { get; private set; }
        public PufFcLayer Fc { get; private set; }

        /// <summary>8 个原型，每个 <see cref="Dim"/> 维，已 L2 归一化。</summary>
        public float[][] Prototypes { get; private set; }

        public static PufModel Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException("path");
            string json = File.ReadAllText(path);
            return Parse(json);
        }

        public static PufModel Parse(string json)
        {
            var file = JsonSerializer.Deserialize<JsonRoot>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            if (file == null) throw new InvalidDataException("PUF 模型 JSON 为空");
            if (file.conv == null || file.conv.Length == 0)
                throw new InvalidDataException("PUF 模型缺少 conv 层");
            if (file.fc == null) throw new InvalidDataException("PUF 模型缺少 fc 层");
            if (file.prototypes == null || file.prototypes.Length == 0)
                throw new InvalidDataException("PUF 模型缺少 prototypes");
            if (file.ids == null || file.ids.Length != file.prototypes.Length)
                throw new InvalidDataException("PUF 模型 ids 与 prototypes 数量不一致");
            if (file.input_points <= 0 || file.dim <= 0)
                throw new InvalidDataException("PUF 模型 input_points/dim 非法");
            if (file.anchors == null) throw new InvalidDataException("PUF 模型缺少 anchors");

            var conv = new PufConvLayer[file.conv.Length];
            for (int i = 0; i < file.conv.Length; i++)
            {
                ConvJson layer = file.conv[i];
                if (layer == null) throw new InvalidDataException("PUF 模型 conv[" + i + "] 为空");
                int expected = layer.out_channels * layer.in_channels * layer.kernel;
                conv[i] = new PufConvLayer
                {
                    OutChannels = layer.out_channels,
                    InChannels = layer.in_channels,
                    Kernel = layer.kernel,
                    Weight = DecodeFloat32(layer.weight, expected, "conv[" + i + "].weight"),
                    Bias = DecodeFloat32(layer.bias, layer.out_channels, "conv[" + i + "].bias")
                };
            }

            var fc = new PufFcLayer
            {
                OutFeatures = file.fc.out_features,
                InFeatures = file.fc.in_features,
                Weight = DecodeFloat32(file.fc.weight,
                    file.fc.out_features * file.fc.in_features, "fc.weight"),
                Bias = DecodeFloat32(file.fc.bias, file.fc.out_features, "fc.bias")
            };

            var prototypes = new float[file.prototypes.Length][];
            for (int i = 0; i < prototypes.Length; i++)
            {
                prototypes[i] = DecodeFloat32(file.prototypes[i], file.dim, "prototypes[" + i + "]");
            }

            PufAnchors anchors = new PufAnchors
            {
                P8StartM = file.anchors.p8[0],
                P8EndM = file.anchors.p8[1],
                P7StartM = file.anchors.p7[0],
                P7EndM = file.anchors.p7[1],
                GuardM = file.anchors.guard_mm / 1000.0,
                NearGuardM = file.anchors.near_guard_mm > 0
                    ? file.anchors.near_guard_mm / 1000.0
                    : file.anchors.guard_mm / 1000.0,
                Windows = file.anchors.windows,
                Points = file.anchors.points
            };
            if (anchors.Points != file.input_points || anchors.Windows <= 0)
                throw new InvalidDataException("PUF 模型 anchors.points 与 input_points 不一致");

            return new PufModel
            {
                Version = file.version,
                Created = file.created,
                InputPoints = file.input_points,
                Dim = file.dim,
                Threshold = file.threshold,
                Ids = (string[])file.ids.Clone(),
                Anchors = anchors,
                ConvLayers = conv,
                Fc = fc,
                Prototypes = prototypes
            };
        }

        static float[] DecodeFloat32(string base64, int expectedCount, string name)
        {
            if (string.IsNullOrEmpty(base64))
                throw new InvalidDataException("PUF 模型 " + name + " 为空");
            byte[] bytes = Convert.FromBase64String(base64);
            if (bytes.Length != expectedCount * 4)
                throw new InvalidDataException("PUF 模型 " + name + " 字节数 " + bytes.Length
                    + "，期望 " + (expectedCount * 4));
            var values = new float[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4, 4));
            }
            return values;
        }

        sealed class JsonRoot
        {
            public string version { get; set; }
            public string created { get; set; }
            public int input_points { get; set; }
            public int dim { get; set; }
            public double threshold { get; set; }
            public string[] ids { get; set; }
            public AnchorsJson anchors { get; set; }
            public ConvJson[] conv { get; set; }
            public FcJson fc { get; set; }
            public string[] prototypes { get; set; }
        }

        sealed class AnchorsJson
        {
            public double[] p8 { get; set; }
            public double[] p7 { get; set; }
            public double guard_mm { get; set; }
            public double near_guard_mm { get; set; }
            public int windows { get; set; }
            public int points { get; set; }
        }

        sealed class ConvJson
        {
            public int out_channels { get; set; }
            public int in_channels { get; set; }
            public int kernel { get; set; }
            public string weight { get; set; }
            public string bias { get; set; }
        }

        sealed class FcJson
        {
            public int out_features { get; set; }
            public int in_features { get; set; }
            public string weight { get; set; }
            public string bias { get; set; }
        }
    }
}
