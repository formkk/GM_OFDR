using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Detection.Core.Puf
{
    /// <summary>
    /// raw patch 产品模型（puf_apc_raw_v1.json）：8 身份 × 8 patch × 256 点原型 + 阈值。
    /// 只做文件读取与 base64 解码，推理见 <see cref="PufRawEvaluator"/>。
    /// </summary>
    public sealed class PufRawModel
    {
        public string Version { get; private set; }
        public string Created { get; private set; }
        public string Representation { get; private set; }
        public int InputPoints { get; private set; }
        public int PatchPoints { get; private set; }
        public int Patches { get; private set; }
        public double Threshold { get; private set; }
        public int SampleN { get; private set; }
        public string Calibration { get; private set; }
        public string[] Ids { get; private set; }
        public PufRawAnchors Anchors { get; private set; }

        /// <summary>模型 schema：v1=1，v2=2；v1 无 conditions。</summary>
        public int SchemaVersion { get; private set; }

        /// <summary>v2 条件键（如 in:1）；v1 为空数组。</summary>
        public string[] ConditionKeys { get; private set; }

        Dictionary<string, Dictionary<string, float[]>> _conditions;

        /// <summary>每个身份一条扁平原型：长度 = Patches × PatchPoints，按 patch 连续排列。</summary>
        public float[][] Prototypes { get; private set; }

        /// <summary>查询条件原型；条件键/身份不存在时返回 false，由调用方回退全局原型。</summary>
        public bool TryGetConditionPrototype(string conditionKey, string identity, out float[] prototype)
        {
            prototype = null;
            if (string.IsNullOrEmpty(conditionKey) || string.IsNullOrEmpty(identity) || _conditions == null)
                return false;
            Dictionary<string, float[]> byId;
            if (!_conditions.TryGetValue(conditionKey, out byId)) return false;
            return byId.TryGetValue(identity, out prototype);
        }

        public static PufRawModel Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException("path");
            return Parse(File.ReadAllText(path));
        }

        public static PufRawModel Parse(string json)
        {
            var file = JsonSerializer.Deserialize<JsonRoot>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            if (file == null) throw new InvalidDataException("raw PUF 模型 JSON 为空");
            if (file.ids == null || file.ids.Length == 0)
                throw new InvalidDataException("raw PUF 模型缺少 ids");
            if (file.prototypes == null || file.prototypes.Length != file.ids.Length)
                throw new InvalidDataException("raw PUF 模型 ids 与 prototypes 数量不一致");
            if (file.input_points <= 0 || file.patch_points <= 0 || file.patches <= 0)
                throw new InvalidDataException("raw PUF 模型点数/patches 非法");
            if (file.patches * file.patch_points != file.input_points)
                throw new InvalidDataException("raw PUF 模型 patches × patch_points 与 input_points 不一致");
            if (file.anchors == null) throw new InvalidDataException("raw PUF 模型缺少 anchors");

            int expected = file.patches * file.patch_points;
            var prototypes = new float[file.prototypes.Length][];
            for (int i = 0; i < prototypes.Length; i++)
            {
                prototypes[i] = DecodeFloat32(file.prototypes[i], expected, "prototypes[" + i + "]");
            }

            var anchors = new PufRawAnchors
            {
                P8StartM = file.anchors.p8[0],
                P8EndM = file.anchors.p8[1],
                P7StartM = file.anchors.p7[0],
                P7EndM = file.anchors.p7[1],
                GuardM = file.anchors.guard_mm / 1000.0,
                NearGuardM = file.anchors.near_guard_mm > 0
                    ? file.anchors.near_guard_mm / 1000.0
                    : file.anchors.guard_mm / 1000.0,
                Points = file.anchors.points,
                WindowMode = file.anchors.window_mode
            };
            if (anchors.Points != file.input_points)
                throw new InvalidDataException("raw PUF 模型 anchors.points 与 input_points 不一致");

            int schemaVersion = file.schema_version ?? 1;
            if (schemaVersion < 1 || schemaVersion > 2)
                throw new InvalidDataException("raw PUF 模型 schema_version " + schemaVersion + " 不受支持");
            if (schemaVersion == 1 && file.conditions != null && file.conditions.Count > 0)
                throw new InvalidDataException("raw PUF 模型 schema v1 不允许 conditions");

            var knownIds = new HashSet<string>(file.ids, StringComparer.Ordinal);
            if (knownIds.Count != file.ids.Length)
                throw new InvalidDataException("raw PUF 模型 ids 存在重复");

            var conditions = new Dictionary<string, Dictionary<string, float[]>>(StringComparer.Ordinal);
            if (file.conditions != null)
            {
                foreach (KeyValuePair<string, ConditionJson> pair in file.conditions)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key))
                        throw new InvalidDataException("raw PUF 模型 condition 键为空");
                    ConditionJson entry = pair.Value;
                    if (entry == null || entry.ids == null || entry.prototypes == null)
                        throw new InvalidDataException("raw PUF 模型 condition " + pair.Key + " 缺少 ids/prototypes");
                    if (entry.ids.Length != entry.prototypes.Length)
                        throw new InvalidDataException("raw PUF 模型 condition " + pair.Key + " ids 与 prototypes 数量不一致");

                    var byId = new Dictionary<string, float[]>(StringComparer.Ordinal);
                    for (int i = 0; i < entry.ids.Length; i++)
                    {
                        string id = entry.ids[i];
                        if (string.IsNullOrWhiteSpace(id))
                            throw new InvalidDataException("raw PUF 模型 condition " + pair.Key + " 身份为空");
                        if (!knownIds.Contains(id))
                            throw new InvalidDataException("raw PUF 模型 condition " + pair.Key
                                + " 身份 " + id + " 不在 ids 中");
                        if (byId.ContainsKey(id))
                            throw new InvalidDataException("raw PUF 模型 condition " + pair.Key
                                + " 身份 " + id + " 重复");
                        byId[id] = DecodeFloat32(entry.prototypes[i], expected,
                            "conditions[" + pair.Key + "][" + id + "]");
                    }
                    conditions[pair.Key] = byId;
                }
            }

            var conditionKeys = new List<string>(conditions.Keys);
            conditionKeys.Sort(StringComparer.Ordinal);

            var model = new PufRawModel
            {
                Version = file.version,
                Created = file.created,
                Representation = file.representation,
                InputPoints = file.input_points,
                PatchPoints = file.patch_points,
                Patches = file.patches,
                Threshold = file.threshold,
                SampleN = file.sample_n,
                Calibration = file.calibration,
                Ids = (string[])file.ids.Clone(),
                Anchors = anchors,
                Prototypes = prototypes,
                SchemaVersion = schemaVersion,
                ConditionKeys = conditionKeys.ToArray()
            };
            model._conditions = conditions;
            return model;
        }

        static float[] DecodeFloat32(string base64, int expectedCount, string name)
        {
            if (string.IsNullOrEmpty(base64))
                throw new InvalidDataException("raw PUF 模型 " + name + " 为空");
            byte[] bytes = Convert.FromBase64String(base64);
            if (bytes.Length != expectedCount * 4)
                throw new InvalidDataException("raw PUF 模型 " + name + " 字节数 " + bytes.Length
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
            public string representation { get; set; }
            public int input_points { get; set; }
            public int patch_points { get; set; }
            public int patches { get; set; }
            public double threshold { get; set; }
            public int sample_n { get; set; }
            public string calibration { get; set; }
            public int? schema_version { get; set; }
            public string[] ids { get; set; }
            public AnchorsJson anchors { get; set; }
            public string[] prototypes { get; set; }
            public Dictionary<string, ConditionJson> conditions { get; set; }
        }

        sealed class ConditionJson
        {
            public string[] ids { get; set; }
            public string[] prototypes { get; set; }
        }

        sealed class AnchorsJson
        {
            public double[] p8 { get; set; }
            public double[] p7 { get; set; }
            public double guard_mm { get; set; }
            public double near_guard_mm { get; set; }
            public int points { get; set; }
            public string window_mode { get; set; }
        }
    }

    /// <summary>raw patch 模型锚点（参考系米）。</summary>
    public sealed class PufRawAnchors
    {
        public double P8StartM;
        public double P8EndM;
        public double P7StartM;
        public double P7EndM;
        public double GuardM;
        public double NearGuardM;
        public int Points;
        public string WindowMode;
    }
}
