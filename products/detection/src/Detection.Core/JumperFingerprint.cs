using System;
using System.Collections.Generic;
using System.Globalization;

namespace Detection.Core
{
    /// <summary>
    /// 跳线指纹参数（不可变语义由调用方保证：一次标定/检查内不得热改）。
    /// 特征只取「远端峰之前的一段」，位于 8×8 输出连接器下游，因此与输入通道和 DUT 内部路径无关。
    /// </summary>
    public sealed class JumperFingerprintConfig
    {
        /// <summary>行→米系数，与指标表保持一致（默认 185 µm/点）。</summary>
        public double PitchM = Lga50CurveMapping.DefaultPitchM;

        /// <summary>远端峰搜索下限（米）。</summary>
        public double AnchorLowM = 10.40;

        /// <summary>远端峰搜索上限（米）。</summary>
        public double AnchorHighM = 12.90;

        /// <summary>从远端峰往前取的段长（米）。</summary>
        public double SegmentBackM = 0.90;

        /// <summary>远端峰前的保护带（米），避开峰的主瓣与旁瓣。</summary>
        public double SegmentGuardM = 0.08;

        /// <summary>重采样点数。</summary>
        public int Points = 2048;

        /// <summary>标定/检查时使用的输入通道（固定输入，避免把输入差异混进指纹）。</summary>
        public int InputChannel = 1;

        /// <summary>
        /// 每个 OUT 口的帧数，多帧取均值降噪；分半重复性也依赖它。
        /// 默认 8：实测同路线前 m 帧平均与后 m 帧平均的相似度中位为 m=1 时 0.24、
        /// m=2 时 0.40、m=4 时 0.55（基准数据集 capture_20261113_140445），
        /// 继续翻倍收益递减，故取 8 兼顾耗时。
        /// </summary>
        public int Frames = 8;

        /// <summary>
        /// 打分时的平移搜索半径（重采样点）。两次采集的锚点有残余错位时，
        /// 固定对齐的同源余弦会被压低；在 ±N 点内取最大重叠段余弦可找回这部分相似度。
        /// 0 表示不平移。默认 2：重采样段相邻点约 0.44 mm，±2 点约 ±0.9 mm，
        /// 实测可把同源下限从 0.06 提到 0.19（基准数据集 capture_20261113_120431）。
        /// </summary>
        public int MaxShift = 2;

        /// <summary>
        /// 去慢变的滑动平均窗长（重采样点）。提取时先减去 w 点滑动平均再归一化，
        /// 只压制低频、保留判别用的细纹波。0 或 1 表示不去慢变。
        /// 默认 4（窗长约 1.6 mm）：跨会话漂移主要是慢变共模，实测把真换位负样本从
        /// 0.310/0.278 压到 0.169/0.141，同源下限只从 0.530 降到 0.489，
        /// 安全窗 0.220→0.320（基准数据集 capture_20261113_140445 → _142707）。
        /// </summary>
        public int DetrendWindow = 4;

        /// <summary>
        /// 判为「相符」所需的最小余弦相似度。默认 0.30：去慢变口径下同源最低 0.489、
        /// 负样本最高 0.169，取两者之间；每次提取保存后会按本次实测重新推导并写回绑定文件。
        /// </summary>
        public double MinSimilarity = 0.30;

        /// <summary>
        /// 判为「不符」所需的领先裕量（最佳口相似度 − 本口相似度）。
        /// 实测异源上限仅 0.08，故默认 0.10；同样以标定推导值为准。
        /// </summary>
        public double MinMargin = 0.10;

        public int RowOf(double meters)
        {
            return (int)Math.Round(meters / PitchM);
        }

        /// <summary>复制一份快照，供绑定文件保存；之后 UI 再改参数不影响已保存的绑定。</summary>
        public JumperFingerprintConfig Clone()
        {
            return new JumperFingerprintConfig
            {
                PitchM = PitchM,
                AnchorLowM = AnchorLowM,
                AnchorHighM = AnchorHighM,
                SegmentBackM = SegmentBackM,
                SegmentGuardM = SegmentGuardM,
                Points = Points,
                InputChannel = InputChannel,
                Frames = Frames,
                MaxShift = MaxShift,
                DetrendWindow = DetrendWindow,
                MinSimilarity = MinSimilarity,
                MinMargin = MinMargin
            };
        }

        /// <summary>参数自检；任一项非法直接抛异常，不做静默兜底。</summary>
        public void Validate()
        {
            if (!(PitchM > 0) || PitchM > 0.01)
                throw new ArgumentOutOfRangeException("PitchM", "行→米系数须在 (0, 0.01] 之间");
            if (!(AnchorLowM > 0))
                throw new ArgumentOutOfRangeException("AnchorLowM", "锚定下限须为正数");
            if (!(AnchorHighM > AnchorLowM))
                throw new ArgumentOutOfRangeException("AnchorHighM", "锚定上限须大于下限");
            if (!(SegmentBackM > 0) || SegmentBackM > 5)
                throw new ArgumentOutOfRangeException("SegmentBackM", "段长须在 (0, 5] 米之间");
            if (SegmentGuardM < 0 || SegmentGuardM >= SegmentBackM)
                throw new ArgumentOutOfRangeException("SegmentGuardM", "保护带须在 [0, 段长) 之间");
            if (Points < 64 || Points > 65536)
                throw new ArgumentOutOfRangeException("Points", "重采样点数须在 64~65536 之间");
            if (InputChannel < 1 || InputChannel > 8)
                throw new ArgumentOutOfRangeException("InputChannel", "输入通道须在 1~8 之间");
            if (Frames < 1 || Frames > 64)
                throw new ArgumentOutOfRangeException("Frames", "帧数须在 1~64 之间");
            if (MaxShift < 0 || MaxShift > 16)
                throw new ArgumentOutOfRangeException("MaxShift", "平移搜索半径须在 0~16 点之间");
            if (DetrendWindow < 0 || DetrendWindow > 64)
                throw new ArgumentOutOfRangeException("DetrendWindow", "去慢变窗长须在 0~64 点之间");
            if (MinSimilarity < 0 || MinSimilarity > 1)
                throw new ArgumentOutOfRangeException("MinSimilarity", "相似度下限须在 0~1 之间");
            if (MinMargin < 0 || MinMargin > 2)
                throw new ArgumentOutOfRangeException("MinMargin", "裕量下限须在 0~2 之间");
        }
    }

    /// <summary>
    /// 一根跳线的一次提取结果（一个模板）。同一根跳线重复提取会累积多个模板，
    /// 比对时取其中最相似的一个，用来容纳插拔、弯曲状态与工况漂移。
    /// </summary>
    public sealed class JumperSample
    {
        public string CreatedUtc;
        public double FarM;
        public int Frames;

        /// <summary>本次提取的分半重复性（余弦）；帧数不足时为 NaN。</summary>
        public double Repeatability = double.NaN;

        public float[] Vector;
    }

    /// <summary>
    /// 一根已注册的跳线（工件）。身份跟着跳线走，不跟着端口走：
    /// 跳线换到别的 OUT 口，仍是同一个 <see cref="Id"/>。
    /// </summary>
    public sealed class JumperRecord
    {
        /// <summary>自动编号，形如 J-26111301（六位注册日期 + 两位当日序号）。</summary>
        public string Id;

        /// <summary>人工备注，可空（如「1m 蓝标」）。</summary>
        public string Label;

        public string CreatedUtc;
        public List<JumperSample> Samples = new List<JumperSample>();

        /// <summary>实测向量与该跳线全部模板的最大相似度；无可用模板返回 NaN。</summary>
        public double Similarity(float[] vector, int maxShift)
        {
            if (vector == null) return double.NaN;
            double best = double.NaN;
            foreach (JumperSample sample in Samples)
            {
                if (sample == null || sample.Vector == null) continue;
                double s = JumperFingerprint.ShiftedCosine(vector, sample.Vector, maxShift);
                if (double.IsNaN(s)) continue;
                if (double.IsNaN(best) || s > best) best = s;
            }
            return best;
        }
    }

    /// <summary>
    /// 跳线台账：跳线库（所有注册过的跳线）+ 工况表（当前 1~8 口各装哪一根）。
    /// 检查时拿实测向量与整个库比对，而不是只与本口模板比，因此能直接认出
    /// 「这根装到了别的口」或「这根根本没注册过」。
    /// </summary>
    public sealed class JumperBinding
    {
        public string CreatedUtc;
        public JumperFingerprintConfig Config = new JumperFingerprintConfig();
        public List<JumperRecord> Registry = new List<JumperRecord>();

        /// <summary>
        /// true 表示这份台账来自 v2 文件：向量是「未去慢变」口径，加载时已把
        /// <c>DetrendWindow</c> 置 0。不写入文件，只用于界面提示。
        /// </summary>
        public bool LegacyWithoutDetrend;

        /// <summary>工况表：下标 1~8 对应 OUT 口，值为跳线 Id；空表示未登记。</summary>
        public string[] Installation = new string[9];

        public JumperRecord FindRecord(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (JumperRecord r in Registry)
            {
                if (string.Equals(r.Id, id, StringComparison.Ordinal)) return r;
            }
            return null;
        }

        /// <summary>某根跳线当前装在哪个口；未安装返回 0。</summary>
        public int PortOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return 0;
            for (int port = 1; port <= 8; port++)
            {
                if (string.Equals(Installation[port], id, StringComparison.Ordinal)) return port;
            }
            return 0;
        }

        public string InstalledAt(int port)
        {
            if (port < 1 || port > 8) return null;
            return string.IsNullOrEmpty(Installation[port]) ? null : Installation[port];
        }

        /// <summary>登记某口安装的跳线；传 null 表示该口空置。</summary>
        public void Install(int port, string id)
        {
            if (port < 1 || port > 8) throw new ArgumentOutOfRangeException("port", "OUT 口须在 1~8 之间");
            if (id != null && FindRecord(id) == null)
                throw new InvalidOperationException("跳线 " + id + " 不在库中，不能登记到 OUT" + port);
            Installation[port] = string.IsNullOrEmpty(id) ? null : id;
        }

        /// <summary>
        /// 生成下一个自动编号：J- + 六位注册日期（yyMMdd）+ 两位当日序号，
        /// 如 J-26111301。序号按日从 01 重编，历史编号不重用。
        /// </summary>
        public string NextId()
        {
            string prefix = "J-" + DateTime.Now.ToString("yyMMdd", CultureInfo.InvariantCulture);
            int max = 0;
            foreach (JumperRecord r in Registry)
            {
                if (r == null || string.IsNullOrEmpty(r.Id) || !r.Id.StartsWith(prefix, StringComparison.Ordinal)) continue;
                int value;
                if (int.TryParse(r.Id.Substring(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > max)
                    max = value;
            }
            return prefix + (max + 1).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>注册一根新跳线并安装到实测口，返回新记录。</summary>
        public JumperRecord Register(JumperMeasurement measurement, string label)
        {
            if (measurement == null) throw new ArgumentNullException("measurement");
            if (measurement.Vector == null) throw new ArgumentException("测量无有效向量，不能注册", "measurement");

            var record = new JumperRecord
            {
                Id = NextId(),
                Label = string.IsNullOrEmpty(label) ? null : label,
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)
            };
            record.Samples.Add(ToSample(measurement));
            Registry.Add(record);
            Install(measurement.Port, record.Id);
            return record;
        }

        /// <summary>把一次新提取追加为已有跳线的模板，并登记到实测口。</summary>
        public JumperSample AppendSample(string id, JumperMeasurement measurement)
        {
            if (measurement == null) throw new ArgumentNullException("measurement");
            if (measurement.Vector == null) throw new ArgumentException("测量无有效向量，不能追加", "measurement");

            JumperRecord record = FindRecord(id);
            if (record == null) throw new InvalidOperationException("跳线 " + id + " 不在库中");

            JumperSample sample = ToSample(measurement);
            record.Samples.Add(sample);
            Install(measurement.Port, record.Id);
            return sample;
        }

        static JumperSample ToSample(JumperMeasurement measurement)
        {
            return new JumperSample
            {
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                FarM = measurement.FarM,
                Frames = measurement.Samples,
                Repeatability = measurement.Repeatability,
                Vector = measurement.Vector
            };
        }
    }

    /// <summary>
    /// 单帧诊断量：锚点位置、峰显著度、与本次模板的余弦。
    /// 只用于检查报告导出，帮助判断「框间一致性低」是少数帧退化还是整口发散；
    /// 不参与判定，也不写入台账。
    /// </summary>
    public sealed class JumperFrameStat
    {
        /// <summary>帧序号，从 1 开始。</summary>
        public int Index;

        /// <summary>该帧的锚点位置（米）。</summary>
        public double AnchorM = double.NaN;

        /// <summary>该帧锚点峰相对段中位电平的高度（dB）。</summary>
        public double ProminenceDb = double.NaN;

        /// <summary>该帧与本口模板的平移余弦；模板不可用时为 NaN。</summary>
        public double TemplateCosine = double.NaN;
    }

    /// <summary>单个 OUT 口的一次实测结果。</summary>
    public sealed class JumperMeasurement
    {
        public int Port;
        public double FarM;
        public int Samples;
        public float[] Vector;

        /// <summary>本口分半重复性（前半帧模板 vs 后半帧模板的余弦）；帧数不足时为 NaN。</summary>
        public double Repeatability = double.NaN;

        /// <summary>本口有效帧两两余弦的最小值，衡量帧间一致性；有效帧不足 2 时为 NaN。</summary>
        public double WorstPair = double.NaN;

        /// <summary>
        /// 剔除「与本口模板最不相似的一帧」后，剩余帧两两余弦的最小值。
        /// 门控用它而不是 <see cref="WorstPair"/>：单帧偶发退化（切换过渡、单帧丢包）
        /// 会被剔除，2 帧及以上退化仍会触发。
        /// </summary>
        public double TrimmedWorstPair = double.NaN;

        /// <summary>锚点峰相对跳线段中位电平的高度（dB），衡量是否有真实反射；无有效帧时为 NaN。</summary>
        public double PeakProminenceDb = double.NaN;

        /// <summary>逐帧诊断量，供检查报告导出；可为空。</summary>
        public List<JumperFrameStat> FrameStats = new List<JumperFrameStat>();
    }

    /// <summary>
    /// 由标定数据推导出的判定阈值建议。
    /// 同源下限取各口分半重复性的最小值，异源上限取各口模板两两余弦的最大值；
    /// 两者必须拉开，否则这套跳线在当前信噪比下无法可靠辨口。
    /// </summary>
    public sealed class JumperThresholdAdvice
    {
        public double GenuineFloor = double.NaN;
        public double ImpostorCeiling = double.NaN;
        public double MinSimilarity;
        public double MinMargin;
        public bool Separable;
    }

    /// <summary>检查结论。</summary>
    public enum JumperVerdict
    {
        /// <summary>该口工况表为空（没有登记跳线）。</summary>
        Missing,

        /// <summary>与登记在该口的跳线一致。</summary>
        Match,

        /// <summary>识别为库中另一根跳线。</summary>
        Mismatch,

        /// <summary>测到了跳线，但库里没有任何一根能匹配上（新工件）。</summary>
        Unregistered,

        /// <summary>有登记，但相似度不足，无法判定。</summary>
        Uncertain
    }

    /// <summary>检查结果的一行，对应一个 OUT 口。</summary>
    public sealed class JumperCheckRow
    {
        public int Port;

        /// <summary>工况表登记的跳线编号；空表示该口未登记。</summary>
        public string ExpectedId;

        /// <summary>工况表登记的跳线备注。</summary>
        public string ExpectedLabel;

        public double FarM;

        /// <summary>本次检查该口的分半重复性，用于判断低相似度是否由信噪比不足导致。</summary>
        public double Repeatability = double.NaN;

        /// <summary>本次检查该口的帧间最差对，用于比对前的采集质量门控。</summary>
        public double WorstPair = double.NaN;

        /// <summary>剔除最差帧后的帧间最差对；判定用的是这个值，<see cref="WorstPair"/> 仅作诊断。</summary>
        public double TrimmedWorstPair = double.NaN;

        /// <summary>本次检查该口的锚点峰显著度（dB），用于识别「光路未切通」。</summary>
        public double PeakProminenceDb = double.NaN;

        /// <summary>质量门控不通过时的原因；为空表示采集质量合格。</summary>
        public string QualityNote;

        /// <summary>实测向量与登记跳线的相似度。</summary>
        public double SelfSimilarity = double.NaN;

        /// <summary>最像的跳线编号。</summary>
        public string BestId;

        /// <summary>最像的跳线当前登记在哪个口；0 表示未安装。</summary>
        public int BestPort;

        public double BestSimilarity = double.NaN;
        public double Margin = double.NaN;
        public JumperVerdict Verdict;

        /// <summary>互换对象：本口测到的是 OUT{k} 的跳线，且 OUT{k} 测到的是本口的，则为 k。</summary>
        public int SwapWith;

        /// <summary>本次判定使用的相似度下限，仅用于把「为什么不确定」显示出来。</summary>
        public double Threshold = double.NaN;

        /// <summary>本次实测向量，仅供诊断导出使用，界面不显示。</summary>
        public float[] MeasuredVector;

        /// <summary>逐帧诊断量，仅供诊断导出使用。</summary>
        public List<JumperFrameStat> FrameStats = new List<JumperFrameStat>();

        public string ExpectedText
        {
            get
            {
                if (string.IsNullOrEmpty(ExpectedId)) return "—";
                return string.IsNullOrEmpty(ExpectedLabel) ? ExpectedId : ExpectedId + " " + ExpectedLabel;
            }
        }

        public string BestText
        {
            get
            {
                if (string.IsNullOrEmpty(BestId)) return "—";
                if (BestPort <= 0) return BestId + "（未安装）";
                return BestPort == Port ? BestId : BestId + " @OUT" + BestPort;
            }
        }

        public string VerdictText
        {
            get
            {
                switch (Verdict)
                {
                    case JumperVerdict.Match: return "相符";
                    case JumperVerdict.Mismatch:
                        if (SwapWith > 0) return "与 OUT" + SwapWith + " 互换";
                        if (BestPort > 0) return "装的是 " + BestId + "（应在 OUT" + BestPort + "）";
                        return "装的是未安装的 " + BestId;
                    case JumperVerdict.Unregistered:
                        return "未注册跳线";
                    case JumperVerdict.Uncertain:
                        if (!string.IsNullOrEmpty(QualityNote))
                        {
                            string head = "采集异常：" + QualityNote;
                            if (string.IsNullOrEmpty(BestId)) return head;
                            string near = "最接近的是 " + BestText
                                + "（相似度 " + BestSimilarity.ToString("F2", CultureInfo.InvariantCulture) + "）";
                            return double.IsNaN(Threshold) || BestSimilarity >= Threshold
                                ? head + "；" + near + "，需复测确认"
                                : head + "；" + near + "，不足以判定";
                        }
                        if (double.IsNaN(BestSimilarity) || double.IsNaN(Threshold)) return "不确定";
                        return "不确定 " + BestSimilarity.ToString("F2", CultureInfo.InvariantCulture)
                            + "<" + Threshold.ToString("F2", CultureInfo.InvariantCulture);
                    default:
                        return string.IsNullOrEmpty(ExpectedId) ? "未登记" : "未测到";
                }
            }
        }
    }

    /// <summary>
    /// 跳线指纹纯函数：锚点定位、段提取与归一化、余弦相似度、标定比对。
    /// 不做 IO、不碰 UI、不读文件（规则 10）。
    /// </summary>
    public static class JumperFingerprint
    {
        /// <summary>
        /// 采集质量门控：帧间一致性的下限。判据是「剔除最差帧后的帧间最差对」
        /// (<see cref="TrimmedWorstPair"/>)，不是原始最小对：单帧偶发退化应该被容忍，
        /// 2 帧及以上退化才拦。基准数据集 capture_20261113_140445 → _142707 实测，
        /// 15 个健康口次剔除后最低 0.141、中位 0.185；已知 3 帧退化的 OUT6 为 −0.065。
        /// 取 0.08 在两簇之间，两侧各留约 0.06 / 0.15。
        /// 注意该值只在「固定输入通道」口径下标定，启用输入轮询需重新定标。
        /// </summary>
        public const double MinWorstPair = 0.08;

        /// <summary>
        /// 采集质量门控：锚点峰相对跳线段中位电平的最小高度（dB）。健康路径实测 37~54 dB，
        /// 光路异常（双峰争霸）时只有 11.6 dB；取 25 dB 在两簇之间，两侧各留约 12 dB。
        /// </summary>
        public const double MinPeakProminenceDb = 25.0;

        /// <summary>
        /// 采集质量门控：有效帧占比下限。丢帧意味着该口采集不完整，低于 3/4 时模板不可信。
        /// </summary>
        public const double MinValidFrameRatio = 0.75;

        /// <summary>
        /// 在比对之前判断这次采集本身是否可信。返回 null 表示合格；否则返回可读原因。
        /// 与身份判定正交：它只回答「测得准不准」，不回答「装的是哪根」。
        /// </summary>
        public static string QualityIssue(JumperMeasurement m, JumperFingerprintConfig cfg)
        {
            if (m == null || m.Vector == null) return "无有效帧";
            if (cfg == null) throw new ArgumentNullException("cfg");

            int need = (int)Math.Ceiling(cfg.Frames * MinValidFrameRatio);
            if (m.Samples < need)
            {
                return "有效帧 " + m.Samples.ToString(CultureInfo.InvariantCulture)
                    + "/" + cfg.Frames.ToString(CultureInfo.InvariantCulture);
            }
            if (!double.IsNaN(m.PeakProminenceDb) && m.PeakProminenceDb < MinPeakProminenceDb)
            {
                return "锚点峰仅高出段中位 " + m.PeakProminenceDb.ToString("F1", CultureInfo.InvariantCulture)
                    + " dB，疑似光路未切通";
            }
            double consistency = double.IsNaN(m.TrimmedWorstPair) ? m.WorstPair : m.TrimmedWorstPair;
            if (!double.IsNaN(consistency) && consistency < MinWorstPair)
            {
                return "帧间一致性 " + consistency.ToString("F2", CultureInfo.InvariantCulture)
                    + "，疑似端面未接好";
            }
            return null;
        }

        /// <summary>
        /// 在 [loRow, hiRow) 内定位最强反射峰。返回行号；区间非法或越界返回 -1。
        /// </summary>
        public static int FindAnchorRow(double[] levels, int loRow, int hiRow)
        {
            if (levels == null || levels.Length == 0) return -1;
            if (loRow < 0) loRow = 0;
            if (hiRow > levels.Length) hiRow = levels.Length;
            if (hiRow - loRow < 1) return -1;

            int best = -1;
            double bestValue = double.NegativeInfinity;
            for (int i = loRow; i < hiRow; i++)
            {
                double v = levels[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                if (v > bestValue)
                {
                    bestValue = v;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// 从 anchorRow 往前取 <c>[anchor − back, anchor − guard)</c>，线性重采样到
        /// <c>cfg.Points</c> 后去均值、单位方差。任一点为 NaN/Inf 时返回 null（该帧作废）。
        /// </summary>
        public static float[] Extract(double[] levels, int anchorRow, JumperFingerprintConfig cfg)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            cfg.Validate();
            if (levels == null) throw new ArgumentNullException("levels");

            int back = (int)Math.Round(cfg.SegmentBackM / cfg.PitchM);
            int guard = (int)Math.Round(cfg.SegmentGuardM / cfg.PitchM);
            int start = anchorRow - back;
            int end = anchorRow - guard;      // 开区间
            if (start < 0 || end > levels.Length || end - start < 8) return null;

            int count = end - start;
            var raw = new double[cfg.Points];
            for (int k = 0; k < cfg.Points; k++)
            {
                double pos = (double)k * (count - 1) / (cfg.Points - 1);
                int i0 = (int)Math.Floor(pos);
                int i1 = Math.Min(i0 + 1, count - 1);
                double frac = pos - i0;
                double v0 = levels[start + i0];
                double v1 = levels[start + i1];
                if (double.IsNaN(v0) || double.IsInfinity(v0) ||
                    double.IsNaN(v1) || double.IsInfinity(v1))
                {
                    return null;
                }
                raw[k] = v0 * (1 - frac) + v1 * frac;
            }

            // 去慢变放在归一化之前：跨会话漂移是低频共模，先减滑动平均再定标，
            // 否则慢变会占据主要方差，把判别用的细纹波压成小数。
            RemoveSlowTrend(raw, cfg.DetrendWindow);

            // 去均值与单位方差放在重采样之后，保证向量本身严格零均值
            double mean = 0.0;
            for (int k = 0; k < cfg.Points; k++) mean += raw[k];
            mean /= cfg.Points;

            double variance = 0.0;
            for (int k = 0; k < cfg.Points; k++)
            {
                double d = raw[k] - mean;
                variance += d * d;
            }
            double sd = Math.Sqrt(variance / cfg.Points);
            if (!(sd > 1e-9)) return null;

            var vector = new float[cfg.Points];
            for (int k = 0; k < cfg.Points; k++) vector[k] = (float)((raw[k] - mean) / sd);
            return vector;
        }

        /// <summary>
        /// 就地减去 <paramref name="window"/> 点居中滑动平均（边界复制），即高通/去慢变。
        /// 窗长 ≤1 或短于 4 点时不做任何事。复杂度 O(n·w)，2048 点默认窗长 4 约 8k 次运算。
        /// </summary>
        static void RemoveSlowTrend(double[] values, int window)
        {
            int w = Math.Min(window, values.Length / 4);
            if (w < 2) return;

            int n = values.Length;
            int left = w / 2;
            var smoothed = new double[n];
            for (int k = 0; k < n; k++)
            {
                double sum = 0.0;
                for (int j = 0; j < w; j++)
                {
                    int idx = k - left + j;
                    if (idx < 0) idx = 0;
                    else if (idx >= n) idx = n - 1;
                    sum += values[idx];
                }
                smoothed[k] = sum / w;
            }
            for (int k = 0; k < n; k++) values[k] -= smoothed[k];
        }

        /// <summary>把多帧向量按均值合成为一个模板，并重新归一化；无有效帧返回 null。</summary>
        public static float[] Average(IList<float[]> vectors)
        {
            if (vectors == null || vectors.Count == 0) return null;
            int n = vectors[0].Length;
            var sum = new double[n];
            int used = 0;
            foreach (float[] v in vectors)
            {
                if (v == null || v.Length != n) continue;
                for (int i = 0; i < n; i++) sum[i] += v[i];
                used++;
            }
            if (used == 0) return null;

            var result = new float[n];
            double mean = 0.0;
            for (int i = 0; i < n; i++)
            {
                sum[i] /= used;
                mean += sum[i];
            }
            mean /= n;

            double variance = 0.0;
            for (int i = 0; i < n; i++)
            {
                double d = sum[i] - mean;
                variance += d * d;
            }
            double sd = Math.Sqrt(variance / n);
            if (!(sd > 1e-9)) return null;

            for (int i = 0; i < n; i++) result[i] = (float)((sum[i] - mean) / sd);
            return result;
        }

        /// <summary>
        /// 分半重复性：前半帧模板与后半帧模板的相似度（与判定同一口径，含平移搜索）。
        /// 低于 2 帧返回 NaN。它衡量「同一根跳线两次独立测量能有多像」，是阈值推导的实测依据。
        /// </summary>
        public static double Repeatability(IList<float[]> vectors, int maxShift)
        {
            if (vectors == null || vectors.Count < 2) return double.NaN;

            int half = vectors.Count / 2;
            var first = new List<float[]>(half);
            var second = new List<float[]>(vectors.Count - half);
            for (int i = 0; i < half; i++) first.Add(vectors[i]);
            for (int i = half; i < vectors.Count; i++) second.Add(vectors[i]);

            float[] a = Average(first);
            float[] b = Average(second);
            if (a == null || b == null) return double.NaN;
            return ShiftedCosine(a, b, maxShift);
        }

        /// <summary>
        /// 剔除「与本批模板最不相似的一帧」后，剩余帧两两余弦的最小值。
        /// 用来做采集质量门控：单帧偶发退化（路由切换过渡、单帧丢包）不该让整个口失效，
        /// 2 帧及以上退化仍会被这个量抓住。有效帧不足 3 时无法剔除，返回 NaN。
        /// </summary>
        public static double TrimmedWorstPair(IList<float[]> vectors, int maxShift)
        {
            if (vectors == null || vectors.Count < 3) return double.NaN;

            // 先按全部有效帧取模板，再找与模板最不相似的一帧；模板含该帧，
            // 只会让它显得更不合群，不影响剔除对象的判断。
            float[] template = Average(vectors);
            if (template == null) return double.NaN;

            int worst = -1;
            double worstCos = double.PositiveInfinity;
            for (int i = 0; i < vectors.Count; i++)
            {
                if (vectors[i] == null) continue;
                double c = ShiftedCosine(vectors[i], template, maxShift);
                if (double.IsNaN(c)) continue;
                if (c < worstCos)
                {
                    worstCos = c;
                    worst = i;
                }
            }
            if (worst < 0) return double.NaN;

            var kept = new List<float[]>(vectors.Count - 1);
            for (int i = 0; i < vectors.Count; i++)
            {
                if (i == worst || vectors[i] == null) continue;
                kept.Add(vectors[i]);
            }
            return WorstPairSimilarity(kept, maxShift);
        }

        /// <summary>
        /// 帧间最差对：有效帧两两相似度的最小值（与判定同一口径）。
        /// 比「分半重复性」更敏感——任一帧明显异常都会把它压下来，用来在比对前门控采集质量。
        /// 低于 2 帧返回 NaN。
        /// </summary>
        public static double WorstPairSimilarity(IList<float[]> vectors, int maxShift)
        {
            if (vectors == null || vectors.Count < 2) return double.NaN;
            double worst = double.PositiveInfinity;
            for (int i = 0; i < vectors.Count; i++)
            {
                if (vectors[i] == null) continue;
                for (int j = i + 1; j < vectors.Count; j++)
                {
                    if (vectors[j] == null) continue;
                    double c = ShiftedCosine(vectors[i], vectors[j], maxShift);
                    if (double.IsNaN(c)) continue;
                    if (c < worst) worst = c;
                }
            }
            return double.IsInfinity(worst) ? double.NaN : worst;
        }

        /// <summary>
        /// 锚点峰相对跳线段中位电平的高度（dB）。用来区分「真的测到了反射」与「光路没切通、
        /// 窗口内只有噪声」：后者虽然也能定位出一个最大值，但高度远低于真实端面反射。
        /// </summary>
        public static double PeakProminenceDb(double[] levels, int anchorRow, JumperFingerprintConfig cfg)
        {
            if (levels == null || cfg == null) return double.NaN;
            if (anchorRow < 0 || anchorRow >= levels.Length) return double.NaN;
            cfg.Validate();

            int back = (int)Math.Round(cfg.SegmentBackM / cfg.PitchM);
            int guard = (int)Math.Round(cfg.SegmentGuardM / cfg.PitchM);
            int start = anchorRow - back;
            int end = anchorRow - guard;
            if (start < 0 || end > levels.Length || end - start < 8) return double.NaN;

            var body = new double[end - start];
            for (int i = 0; i < body.Length; i++) body[i] = levels[start + i];
            Array.Sort(body);

            double level = levels[anchorRow];
            double median = body[body.Length / 2];
            double prominence = level - median;
            return double.IsNaN(prominence) || double.IsInfinity(prominence) ? double.NaN : prominence;
        }

        /// <summary>
        /// 由标定实测推导判定阈值：
        /// 同源下限 = 各口分半重复性的最小值，异源上限 = 各口模板两两相似度的最大值。
        /// 阈值取两者之间，而不是写死一个绝对数。
        /// 相似度与判定共用 <see cref="ShiftedCosine"/>，否则阈值与打分不在同一口径。
        /// </summary>
        public static JumperThresholdAdvice AdviseThresholds(IList<JumperMeasurement> measured, int maxShift)
        {
            if (measured == null) throw new ArgumentNullException("measured");
            var advice = new JumperThresholdAdvice();

            double genuine = double.PositiveInfinity;
            bool hasGenuine = false;
            foreach (JumperMeasurement m in measured)
            {
                if (m == null || m.Vector == null) continue;
                if (double.IsNaN(m.Repeatability)) continue;
                genuine = Math.Min(genuine, m.Repeatability);
                hasGenuine = true;
            }

            double impostor = 0.0;
            for (int i = 0; i < measured.Count; i++)
            {
                JumperMeasurement a = measured[i];
                if (a == null || a.Vector == null) continue;
                for (int j = i + 1; j < measured.Count; j++)
                {
                    JumperMeasurement b = measured[j];
                    if (b == null || b.Vector == null || a.Port == b.Port) continue;
                    double s = ShiftedCosine(a.Vector, b.Vector, maxShift);
                    if (!double.IsNaN(s) && s > impostor) impostor = s;
                }
            }
            advice.ImpostorCeiling = impostor;

            if (!hasGenuine)
            {
                advice.MinSimilarity = 0.0;
                advice.MinMargin = 0.05;
                advice.Separable = false;
                return advice;
            }

            advice.GenuineFloor = genuine;
            advice.Separable = genuine > impostor + 0.02;
            advice.MinSimilarity = Math.Max(0.10, genuine - 0.10);
            advice.MinMargin = Math.Max(0.05, (genuine - impostor) / 2.0);
            return advice;
        }

        /// <summary>余弦相似度；任一向量为空或零范数返回 NaN。</summary>
        public static double Cosine(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return double.NaN;
            double dot = 0.0, na = 0.0, nb = 0.0;
            for (int i = 0; i < a.Length; i++)
            {
                dot += (double)a[i] * b[i];
                na += (double)a[i] * a[i];
                nb += (double)b[i] * b[i];
            }
            if (!(na > 0) || !(nb > 0)) return double.NaN;
            return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
        }

        /// <summary>
        /// 平移搜索余弦：在 ±<paramref name="maxShift"/> 点内逐点平移，对重叠段各自去均值后
        /// 求余弦，取最大值。用来吃掉两次采集之间锚点的残余错位（放大到相同坐标网格后才对齐）。
        /// <paramref name="maxShift"/> ≤ 0 时退化为 <see cref="Cosine"/>。
        /// </summary>
        public static double ShiftedCosine(float[] a, float[] b, int maxShift)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return double.NaN;
            if (maxShift <= 0) return Cosine(a, b);

            int n = a.Length;
            int limit = Math.Min(maxShift, n / 4);
            double best = double.NaN;
            for (int shift = -limit; shift <= limit; shift++)
            {
                int startA = shift > 0 ? shift : 0;
                int startB = shift < 0 ? -shift : 0;
                int len = n - Math.Abs(shift);
                if (len < 8) continue;

                double meanA = 0.0, meanB = 0.0;
                for (int i = 0; i < len; i++)
                {
                    meanA += a[startA + i];
                    meanB += b[startB + i];
                }
                meanA /= len;
                meanB /= len;

                double dot = 0.0, na = 0.0, nb = 0.0;
                for (int i = 0; i < len; i++)
                {
                    double x = a[startA + i] - meanA;
                    double y = b[startB + i] - meanB;
                    dot += x * y;
                    na += x * x;
                    nb += y * y;
                }
                if (!(na > 0) || !(nb > 0)) continue;
                double c = dot / (Math.Sqrt(na) * Math.Sqrt(nb));
                if (double.IsNaN(best) || c > best) best = c;
            }
            return best;
        }

        /// <summary>
        /// 用跳线库比对实测结果。先按「一根跳线只能出现在一个口」做全局一对一分配，
        /// 再逐口判定：本口未登记 → Missing；识别为本口登记的那根 → Match；
        /// 识别为库里另一根 → Mismatch（两两对调时填 SwapWith）；
        /// 与全库都不像 → Unregistered（新工件）；测量本身不可信 → Uncertain。
        /// 与「端口模板」相比，这里比对的是整库，因此部分更换、跨口换线和未注册跳线
        /// 都能被直接指认，而不是只剩一个本口相似度。
        /// </summary>
        public static JumperCheckRow[] Compare(JumperBinding binding, IList<JumperMeasurement> measured)
        {
            if (binding == null) throw new ArgumentNullException("binding");
            if (measured == null) throw new ArgumentNullException("measured");

            int n = measured.Count;
            List<JumperRecord> records = binding.Registry;
            int m = records.Count;

            // 相似度矩阵：行 = 实测口，列 = 库中跳线（与该跳线所有模板的最大余弦）
            var sim = new double[n, m];
            for (int p = 0; p < n; p++)
            {
                JumperMeasurement sample = measured[p];
                for (int k = 0; k < m; k++)
                {
                    sim[p, k] = sample == null || sample.Vector == null
                        ? double.NaN
                        : records[k].Similarity(sample.Vector, binding.Config.MaxShift);
                }
            }

            // 先按口判采集质量：不合格的口不参与全局一对一分配，避免把正常口的匹配抢走；
            // 但仍单独算「最接近哪一根」，让操作员知道该复测哪个口。
            var quality = new string[n];
            for (int p = 0; p < n; p++)
                quality[p] = measured[p] == null ? null : QualityIssue(measured[p], binding.Config);

            // 按相似度降序贪心分配，每行每列各用一次
            var order = new List<int[]>();
            for (int p = 0; p < n; p++)
            {
                if (quality[p] != null) continue;
                for (int k = 0; k < m; k++)
                {
                    if (double.IsNaN(sim[p, k])) continue;
                    order.Add(new[] { p, k });
                }
            }
            order.Sort(delegate(int[] a, int[] b)
            {
                return sim[b[0], b[1]].CompareTo(sim[a[0], a[1]]);
            });

            var assignedK = new int[n];
            var assignedP = new int[m];
            for (int i = 0; i < n; i++) assignedK[i] = -1;
            for (int i = 0; i < m; i++) assignedP[i] = -1;
            foreach (int[] pair in order)
            {
                int p = pair[0];
                int k = pair[1];
                if (assignedK[p] >= 0 || assignedP[k] >= 0) continue;
                assignedK[p] = k;
                assignedP[k] = p;
            }

            var rows = new JumperCheckRow[n];
            for (int p = 0; p < n; p++)
            {
                JumperMeasurement sample = measured[p];
                if (sample == null)
                {
                    rows[p] = new JumperCheckRow { Verdict = JumperVerdict.Missing };
                    continue;
                }

                var row = new JumperCheckRow
                {
                    Port = sample.Port,
                    FarM = sample.FarM,
                    Repeatability = sample.Repeatability,
                    WorstPair = sample.WorstPair,
                    TrimmedWorstPair = sample.TrimmedWorstPair,
                    PeakProminenceDb = sample.PeakProminenceDb,
                    MeasuredVector = sample.Vector,
                    FrameStats = sample.FrameStats ?? new List<JumperFrameStat>(),
                    Threshold = binding.Config.MinSimilarity
                };
                rows[p] = row;

                string expectedId = binding.InstalledAt(sample.Port);
                row.ExpectedId = expectedId;
                JumperRecord own = binding.FindRecord(expectedId);
                if (own != null)
                {
                    int ownIndex = records.IndexOf(own);
                    if (ownIndex >= 0) row.SelfSimilarity = sim[p, ownIndex];
                }
                row.ExpectedLabel = own == null ? null : own.Label;

                // 采集质量不合格：判「不确定」，但仍然给出最接近的跳线（不参与分配、不占用库中名额）
                row.QualityNote = quality[p];
                if (row.QualityNote != null)
                {
                    int near = -1;
                    double nearSim = double.NaN;
                    for (int k = 0; k < m; k++)
                    {
                        if (double.IsNaN(sim[p, k])) continue;
                        if (near < 0 || sim[p, k] > nearSim)
                        {
                            near = k;
                            nearSim = sim[p, k];
                        }
                    }
                    if (near >= 0)
                    {
                        row.BestId = records[near].Id;
                        row.BestSimilarity = nearSim;
                        row.BestPort = binding.PortOf(row.BestId);
                    }
                    row.Verdict = JumperVerdict.Uncertain;
                    continue;
                }

                int best = assignedK[p];
                bool reliable = false;
                if (best >= 0)
                {
                    row.BestId = records[best].Id;
                    row.BestSimilarity = sim[p, best];
                    row.BestPort = binding.PortOf(row.BestId);
                    reliable = row.BestSimilarity >= binding.Config.MinSimilarity;

                    double second = double.NegativeInfinity;
                    for (int k = 0; k < m; k++)
                    {
                        if (k == best || double.IsNaN(sim[p, k])) continue;
                        if (sim[p, k] > second) second = sim[p, k];
                    }
                    row.Margin = double.IsNegativeInfinity(second) ? double.NaN : row.BestSimilarity - second;
                }

                if (string.IsNullOrEmpty(expectedId))
                {
                    // 本口没有登记：测到库里某根说明装错了口，测不到任何已知跳线则就是空置/未登记
                    row.Verdict = reliable ? JumperVerdict.Mismatch : JumperVerdict.Missing;
                    continue;
                }

                if (!reliable)
                {
                    // 质量门控已在前面通过，这里的低相似度属于「测得可信、但确实不是它」
                    row.Verdict = JumperVerdict.Unregistered;
                    continue;
                }

                if (string.Equals(row.BestId, expectedId, StringComparison.Ordinal))
                {
                    row.Verdict = JumperVerdict.Match;
                    continue;
                }

                row.Verdict = JumperVerdict.Mismatch;
                for (int q = 0; q < n; q++)
                {
                    if (q == p || assignedK[q] < 0) continue;
                    if (string.Equals(records[assignedK[q]].Id, expectedId, StringComparison.Ordinal))
                    {
                        row.SwapWith = measured[q].Port;
                        break;
                    }
                }
            }
            return rows;
        }
    }
}
