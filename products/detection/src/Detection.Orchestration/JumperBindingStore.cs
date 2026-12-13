using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Detection.Core;

namespace Detection.Orchestration
{
    /// <summary>
    /// 跳线台账文件读写（v3：跳线库 + 工况表 + 去慢变窗长）。
    /// 文本格式、零依赖、可人工检查：
    /// <code>
    /// # jumper-binding v3
    /// created 2026-11-13T08:00:00.0000000Z
    /// pitch 0.000185
    /// anchorLow 10.4
    /// anchorHigh 12.9
    /// back 0.9
    /// guard 0.08
    /// points 2048
    /// input 1
    /// maxShift 2
    /// detrend 4
    /// minSimilarity 0.3
    /// minMargin 0.1
    /// jumper J-26111301 label 1m_蓝标 created 2026-11-13T08:00:00.0000000Z
    /// sample J-26111301 created 2026-11-13T08:00:00.0000000Z far 11.1413 frames 8 rep 0.31 vec &lt;base64&gt;
    /// port 1 J-26111301
    /// </code>
    /// 一根跳线可以有多条 sample（重复提取累积模板），比对时取最大相似度。
    /// 向量以 float32 小端 + Base64 存储，避免浮点文本误差。
    /// v2 文件没有 detrend 行：它的向量是「未去慢变」口径，加载时按 W=0 解释，
    /// 检查也会沿用 W=0，因此仍可直接用于日常检查，不必重新注册。
    /// v1 是「端口模板」旧模型，向量含义不同，直接拒绝。
    /// </summary>
    public static class JumperBindingStore
    {
        public const string FormatTag = "jumper-binding";
        public const int Version = 3;

        /// <summary>能按现有模型解释的最早版本；v2 缺 detrend 行，按 W=0 处理。</summary>
        public const int MinVersion = 2;

        public static void Save(string path, JumperBinding binding)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空", "path");
            if (binding == null) throw new ArgumentNullException("binding");

            var sb = new StringBuilder();
            sb.Append("# ").Append(FormatTag).Append(" v").Append(Version).Append('\n');
            sb.Append("created ").Append(binding.CreatedUtc ?? DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)).Append('\n');

            JumperFingerprintConfig c = binding.Config;
            sb.Append("pitch ").Append(Num(c.PitchM)).Append('\n');
            sb.Append("anchorLow ").Append(Num(c.AnchorLowM)).Append('\n');
            sb.Append("anchorHigh ").Append(Num(c.AnchorHighM)).Append('\n');
            sb.Append("back ").Append(Num(c.SegmentBackM)).Append('\n');
            sb.Append("guard ").Append(Num(c.SegmentGuardM)).Append('\n');
            sb.Append("points ").Append(c.Points.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("input ").Append(c.InputChannel.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("maxShift ").Append(c.MaxShift.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("detrend ").Append(c.DetrendWindow.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("minSimilarity ").Append(Num(c.MinSimilarity)).Append('\n');
            sb.Append("minMargin ").Append(Num(c.MinMargin)).Append('\n');

            foreach (JumperRecord record in binding.Registry)
            {
                sb.Append("jumper ").Append(record.Id);
                sb.Append(" label ").Append(string.IsNullOrEmpty(record.Label) ? "-" : record.Label.Replace(' ', '_'));
                sb.Append(" created ").Append(record.CreatedUtc ?? "-").Append('\n');

                foreach (JumperSample sample in record.Samples)
                {
                    sb.Append("sample ").Append(record.Id);
                    sb.Append(" created ").Append(sample.CreatedUtc ?? "-");
                    sb.Append(" far ").Append(Num(sample.FarM));
                    sb.Append(" frames ").Append(sample.Frames.ToString(CultureInfo.InvariantCulture));
                    sb.Append(" rep ").Append(Num(sample.Repeatability));
                    sb.Append(" vec ").Append(Encode(sample.Vector)).Append('\n');
                }
            }

            for (int port = 1; port <= 8; port++)
            {
                sb.Append("port ").Append(port.ToString(CultureInfo.InvariantCulture));
                sb.Append(' ').Append(binding.InstalledAt(port) ?? "-").Append('\n');
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static JumperBinding Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空", "path");
            if (!File.Exists(path)) throw new FileNotFoundException("绑定文件不存在", path);

            string[] lines = File.ReadAllLines(path);
            if (lines.Length == 0 || !lines[0].StartsWith("# " + FormatTag, StringComparison.Ordinal))
                throw new InvalidDataException("不是跳线绑定文件：" + path);

            int version = ReadVersion(lines[0]);
            if (version < MinVersion || version > Version)
            {
                throw new InvalidDataException("绑定文件版本 v" + version.ToString(CultureInfo.InvariantCulture)
                    + " 不受支持，需要 v" + MinVersion.ToString(CultureInfo.InvariantCulture)
                    + "~v" + Version.ToString(CultureInfo.InvariantCulture) + "：" + path);
            }

            var binding = new JumperBinding();
            JumperFingerprintConfig c = binding.Config;

            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                string[] parts = line.Split(' ');
                if (parts.Length < 1) continue;

                switch (parts[0])
                {
                    case "created":
                        binding.CreatedUtc = parts.Length > 1 ? parts[1] : null;
                        break;
                    case "pitch":
                        c.PitchM = ReadDouble(parts, 1);
                        break;
                    case "anchorLow":
                        c.AnchorLowM = ReadDouble(parts, 1);
                        break;
                    case "anchorHigh":
                        c.AnchorHighM = ReadDouble(parts, 1);
                        break;
                    case "back":
                        c.SegmentBackM = ReadDouble(parts, 1);
                        break;
                    case "guard":
                        c.SegmentGuardM = ReadDouble(parts, 1);
                        break;
                    case "points":
                        c.Points = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        break;
                    case "input":
                        c.InputChannel = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        break;
                    case "maxShift":
                        c.MaxShift = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        break;
                    case "detrend":
                        c.DetrendWindow = int.Parse(parts[1], CultureInfo.InvariantCulture);
                        break;
                    case "minSimilarity":
                        c.MinSimilarity = ReadDouble(parts, 1);
                        break;
                    case "minMargin":
                        c.MinMargin = ReadDouble(parts, 1);
                        break;
                    case "jumper":
                        binding.Registry.Add(ParseJumper(parts));
                        break;
                    case "sample":
                        ParseSample(binding, parts);
                        break;
                    case "port":
                        ParsePort(binding, parts);
                        break;
                    default:
                        throw new InvalidDataException("无法识别的字段：" + parts[0]);
                }
            }

            // v2 没有 detrend 行：它的向量是未去慢变口径，只能按 W=0 解释，
            // 检查时也沿用 W=0。这是对该文件生成口径的还原，不是猜测值。
            if (version < 3)
            {
                c.DetrendWindow = 0;
                binding.LegacyWithoutDetrend = true;
            }

            c.Validate();
            if (binding.Registry.Count == 0)
                throw new InvalidDataException("绑定文件不含任何跳线");
            foreach (JumperRecord record in binding.Registry)
            {
                if (record.Samples.Count == 0)
                    throw new InvalidDataException("跳线 " + record.Id + " 不含任何模板");
            }
            for (int port = 1; port <= 8; port++)
            {
                string id = binding.InstalledAt(port);
                if (id != null && binding.FindRecord(id) == null)
                    throw new InvalidDataException("OUT" + port + " 登记的跳线 " + id + " 不在库中");
            }
            return binding;
        }

        /// <summary>从首行 <c># jumper-binding vN</c> 解析版本号；认不出直接抛错。</summary>
        static int ReadVersion(string header)
        {
            string text = header.Trim();
            int space = text.LastIndexOf(' ');
            int version;
            if (space < 0 || !int.TryParse(text.Substring(space + 1).TrimStart('v', 'V'),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out version))
            {
                throw new InvalidDataException("无法识别绑定文件版本：" + header);
            }
            return version;
        }

        static JumperRecord ParseJumper(string[] parts)
        {
            if (parts.Length < 2) throw new InvalidDataException("jumper 行缺编号");
            var record = new JumperRecord { Id = parts[1] };
            for (int i = 2; i + 1 < parts.Length; i += 2)
            {
                switch (parts[i])
                {
                    case "label":
                        record.Label = parts[i + 1] == "-" ? null : parts[i + 1].Replace('_', ' ');
                        break;
                    case "created":
                        record.CreatedUtc = parts[i + 1] == "-" ? null : parts[i + 1];
                        break;
                }
            }
            return record;
        }

        static void ParseSample(JumperBinding binding, string[] parts)
        {
            if (parts.Length < 2) throw new InvalidDataException("sample 行缺跳线编号");
            JumperRecord record = binding.FindRecord(parts[1]);
            if (record == null)
                throw new InvalidDataException("sample 引用了未定义的跳线：" + parts[1]);

            var sample = new JumperSample();
            for (int i = 2; i + 1 < parts.Length; i += 2)
            {
                switch (parts[i])
                {
                    case "created":
                        sample.CreatedUtc = parts[i + 1] == "-" ? null : parts[i + 1];
                        break;
                    case "far":
                        sample.FarM = ReadDouble(parts, i + 1);
                        break;
                    case "frames":
                        sample.Frames = int.Parse(parts[i + 1], CultureInfo.InvariantCulture);
                        break;
                    case "rep":
                        sample.Repeatability = ReadDouble(parts, i + 1);
                        break;
                    case "vec":
                        sample.Vector = Decode(parts[i + 1]);
                        break;
                }
            }
            if (sample.Vector == null)
                throw new InvalidDataException("跳线 " + record.Id + " 的 sample 缺 vec 字段");
            record.Samples.Add(sample);
        }

        static void ParsePort(JumperBinding binding, string[] parts)
        {
            if (parts.Length < 3) throw new InvalidDataException("port 行缺参数");
            int port = int.Parse(parts[1], CultureInfo.InvariantCulture);
            if (port < 1 || port > 8) throw new InvalidDataException("port 行端口越界：" + port);
            binding.Installation[port] = parts[2] == "-" ? null : parts[2];
        }

        static string Num(double value)
        {
            return double.IsNaN(value) ? "nan" : value.ToString("R", CultureInfo.InvariantCulture);
        }

        static double ReadDouble(string[] parts, int index)
        {
            if (string.Equals(parts[index], "nan", StringComparison.OrdinalIgnoreCase)) return double.NaN;
            return double.Parse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Encode(float[] vector)
        {
            var bytes = new byte[vector.Length * 4];
            Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        static float[] Decode(string text)
        {
            byte[] bytes = Convert.FromBase64String(text);
            if (bytes.Length % 4 != 0) throw new InvalidDataException("vec 长度不是 4 的倍数");
            var vector = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, vector, 0, bytes.Length);
            return vector;
        }
    }
}
