using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Detection.Core;
using Detection.Orchestration;

namespace Detection.Tests
{
    /// <summary>
    /// 跳线指纹离线用例：锚点定位、段提取归一化、余弦、绑定文件往返、判口规则。
    /// 不接硬件，可在任意环境执行。
    /// </summary>
    internal static class JumperFingerprintTests
    {
        static void Check(ref int failures, string name, bool ok, string detail = null)
        {
            if (ok)
            {
                Console.WriteLine("PASS " + name);
                return;
            }
            failures++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
        }

        static bool Near(double a, double b, double tol)
        {
            return Math.Abs(a - b) <= tol;
        }

        static float[] Unit(int seed, int n)
        {
            var rng = new Random(seed);
            var v = new float[n];
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                v[i] = (float)(rng.NextDouble() - 0.5);
                sum += (double)v[i] * v[i];
            }
            double norm = Math.Sqrt(sum);
            for (int i = 0; i < n; i++) v[i] = (float)(v[i] / norm);
            return v;
        }

        static JumperFingerprintConfig SmallConfig()
        {
            return new JumperFingerprintConfig
            {
                Points = 256,
                AnchorLowM = 0.10,
                AnchorHighM = 1.00,
                SegmentBackM = 0.20,
                SegmentGuardM = 0.02,
                Frames = 1,
                InputChannel = 1,
                MinSimilarity = 0.50,
                MinMargin = 0.15
            };
        }

        public static void Run(ref int failures)
        {
            RunAnchorAndExtract(ref failures);
            RunDetrend(ref failures);
            RunCosineAndAverage(ref failures);
            RunShift(ref failures);
            RunRepeatability(ref failures);
            RunThresholdAdvice(ref failures);
            RunIdFormat(ref failures);
            RunStoreRoundTrip(ref failures);
            RunLegacyV2Load(ref failures);
            RunCompare(ref failures);
            RunSwap(ref failures);
            RunPartialReplace(ref failures);
            RunCrossPort(ref failures);
            RunUnregistered(ref failures);
            RunQualityNearest(ref failures);
            RunTrimmedConsistency(ref failures);
            RunFrameStatsExport(ref failures);
        }

        /// <summary>按顺序注册 n 根跳线，第 i 根装在 OUT(i+1)。</summary>
        static JumperBinding BuildBinding(JumperFingerprintConfig cfg, params float[][] vectors)
        {
            var binding = new JumperBinding { Config = cfg.Clone() };
            for (int i = 0; i < vectors.Length; i++)
            {
                binding.Register(new JumperMeasurement
                {
                    Port = i + 1,
                    Vector = vectors[i],
                    FarM = 11.0 + i * 0.1,
                    Samples = 8,
                    Repeatability = 0.4
                }, null);
            }
            return binding;
        }

        static JumperMeasurement Measured(int port, float[] vector, double repeatability = 0.4,
            double worstPair = 0.30, double prominenceDb = 45.0, double trimmedWorst = double.NaN)
        {
            return new JumperMeasurement
            {
                Port = port,
                Vector = vector,
                Samples = 8,
                Repeatability = repeatability,
                WorstPair = worstPair,
                TrimmedWorstPair = trimmedWorst,
                PeakProminenceDb = prominenceDb
            };
        }

        static void RunSwap(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            float[] t1 = Unit(71, n);
            float[] t2 = Unit(72, n);
            float[] t3 = Unit(73, n);
            JumperBinding binding = BuildBinding(cfg, t1, t2, t3);

            // OUT1 与 OUT2 的跳线对调，OUT3 不动
            var measured = new[]
            {
                Measured(1, t2),
                Measured(2, t1),
                Measured(3, t3)
            };
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, measured);

            Check(ref failures, "互换：OUT1 判为不符", rows[0].Verdict == JumperVerdict.Mismatch, rows[0].VerdictText);
            Check(ref failures, "互换：OUT1 指出与 OUT2 互换", rows[0].SwapWith == 2, rows[0].VerdictText);
            Check(ref failures, "互换：OUT1 文案", rows[0].VerdictText == "与 OUT2 互换", rows[0].VerdictText);
            Check(ref failures, "互换：OUT2 指出与 OUT1 互换", rows[1].SwapWith == 1, rows[1].VerdictText);
            Check(ref failures, "互换：OUT3 仍判为相符", rows[2].Verdict == JumperVerdict.Match, rows[2].VerdictText);
        }

        /// <summary>部分更换：只换 OUT5 的线，其余不动。</summary>
        static void RunPartialReplace(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            float[] t1 = Unit(81, n);
            float[] t2 = Unit(82, n);
            float[] t3 = Unit(83, n);
            JumperBinding binding = BuildBinding(cfg, t1, t2, t3);
            binding.Install(5, null);

            // 换上一根新线，单独提取后注册为当日第 4 根并登记到 OUT5
            float[] fresh = Unit(84, n);
            JumperRecord created = binding.Register(Measured(5, fresh), "新换");
            string expectedId = "J-" + DateTime.Now.ToString("yyMMdd", CultureInfo.InvariantCulture) + "04";
            Check(ref failures, "部分更换：新跳线按当日序号编号", created.Id == expectedId, created.Id);
            Check(ref failures, "部分更换：工况表登记到 OUT5", binding.InstalledAt(5) == created.Id);

            var measured = new[]
            {
                Measured(1, t1), Measured(2, t2), Measured(3, t3),
                Measured(4, Unit(85, n)), Measured(5, fresh)
            };
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, measured);
            Check(ref failures, "部分更换：换上的口判为相符", rows[4].Verdict == JumperVerdict.Match, rows[4].VerdictText);
            Check(ref failures, "部分更换：未动的口仍相符",
                rows[0].Verdict == JumperVerdict.Match && rows[1].Verdict == JumperVerdict.Match);
        }

        /// <summary>跨口换线：同一根跳线从 OUT1 移到 OUT3，按新工况登记后仍认得出。</summary>
        static void RunCrossPort(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            float[] t1 = Unit(91, n);
            float[] t2 = Unit(92, n);
            JumperBinding binding = BuildBinding(cfg, t1, t2);

            binding.Install(1, null);
            binding.Install(3, binding.Registry[0].Id);

            var measured = new[] { Measured(2, t2), Measured(3, t1) };
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, measured);
            Check(ref failures, "跨口：跳线移到 OUT3 后仍判相符",
                rows[1].Verdict == JumperVerdict.Match, rows[1].VerdictText);
            Check(ref failures, "跨口：OUT2 不受影响", rows[0].Verdict == JumperVerdict.Match, rows[0].VerdictText);
        }

        static void RunUnregistered(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.Frames = 8;   // 有效帧门控需要 3/4 门槛，这里用真实的 8 帧口径
            int n = cfg.Points;
            JumperBinding binding = BuildBinding(cfg, Unit(101, n), Unit(102, n));

            // 采集正常但向量与全库都不像 → 未注册跳线
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding,
                new[] { Measured(1, Unit(103, n), 0.4), Measured(2, Unit(102, n)) });
            Check(ref failures, "未注册：低相似度但采集正常判为未注册",
                rows[0].Verdict == JumperVerdict.Unregistered, rows[0].VerdictText);

            // 帧间一致性极低 → 采集质量门控拦截，判为不确定并给出原因
            JumperCheckRow[] weak = JumperFingerprint.Compare(binding,
                new[] { Measured(1, Unit(104, n), 0.01, worstPair: 0.02), Measured(2, Unit(102, n)) });
            Check(ref failures, "质量门控：帧间一致性极低判为不确定",
                weak[0].Verdict == JumperVerdict.Uncertain, weak[0].VerdictText);
            Check(ref failures, "质量门控：文案指出帧间一致性",
                weak[0].VerdictText.Contains("帧间一致性"), weak[0].VerdictText);

            // 锚点峰低于段中位 25 dB → 疑似光路未切通
            JumperCheckRow[] dark = JumperFingerprint.Compare(binding,
                new[] { Measured(1, Unit(105, n), 0.4, prominenceDb: 12.0), Measured(2, Unit(102, n)) });
            Check(ref failures, "质量门控：锚点峰过低判为不确定",
                dark[0].Verdict == JumperVerdict.Uncertain, dark[0].VerdictText);
            Check(ref failures, "质量门控：文案指出光路未切通",
                dark[0].VerdictText.Contains("光路未切通"), dark[0].VerdictText);

            // 有效帧不足 3/4 → 采集不完整
            var few = Measured(1, Unit(106, n));
            few.Samples = 4;
            JumperCheckRow[] partial = JumperFingerprint.Compare(binding, new[] { few, Measured(2, Unit(102, n)) });
            Check(ref failures, "质量门控：有效帧不足判为不确定",
                partial[0].Verdict == JumperVerdict.Uncertain, partial[0].VerdictText);
        }

        /// <summary>
        /// 质量不合格的口不参与全局一对一分配，但仍要指出最接近的跳线；
        /// 否则「异常口抢走正常口的匹配」会把一个本来能判准的口也拉成未注册。
        /// </summary>
        static void RunQualityNearest(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.Frames = 8;
            int n = cfg.Points;
            float[] t1 = Unit(111, n);
            float[] t2 = Unit(112, n);
            JumperBinding binding = BuildBinding(cfg, t1, t2);

            // OUT1 采集质量不合格，但它的向量恰好最像 OUT2 的线
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, new[]
            {
                Measured(1, t2, worstPair: 0.02),
                Measured(2, t2)
            });

            Check(ref failures, "质量门控：异常口仍判不确定",
                rows[0].Verdict == JumperVerdict.Uncertain, rows[0].VerdictText);
            Check(ref failures, "质量门控：异常口仍指出最接近的跳线",
                rows[0].BestId == binding.Registry[1].Id, rows[0].BestId);
            Check(ref failures, "质量门控：文案给出最接近的跳线",
                rows[0].VerdictText.Contains("最接近的是"), rows[0].VerdictText);
            Check(ref failures, "质量门控：异常口不抢占正常口的匹配",
                rows[1].Verdict == JumperVerdict.Match, rows[1].VerdictText);
        }

        /// <summary>
        /// 门控统计量：剔除 1 帧后的帧间最差对。单帧偶发退化应被容忍，2 帧退化仍要拦。
        /// </summary>
        static void RunTrimmedConsistency(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            float[] baseVector = Unit(131, n);
            var frames = new List<float[]>();
            for (int i = 0; i < 7; i++) frames.Add(baseVector);
            frames.Add(Unit(132, n));                    // 只有 1 帧完全无关

            double one = JumperFingerprint.TrimmedWorstPair(frames, cfg.MaxShift);
            Check(ref failures, "门控：单帧退化剔除后恢复", one > 0.95, one.ToString("F3"));

            frames.Add(Unit(133, n));                    // 变成 2 帧无关
            double two = JumperFingerprint.TrimmedWorstPair(frames, cfg.MaxShift);
            Check(ref failures, "门控：两帧退化仍触发", two < 0.30, two.ToString("F3"));

            Check(ref failures, "门控：帧数不足 3 返回 NaN",
                double.IsNaN(JumperFingerprint.TrimmedWorstPair(new[] { baseVector, baseVector }, cfg.MaxShift)));
        }

        /// <summary>检查报告 v2：逐帧锚点 / 显著度 / 对模板余弦随报告落盘。</summary>
        static void RunFrameStatsExport(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.Frames = 8;
            int n = cfg.Points;
            JumperBinding binding = BuildBinding(cfg, Unit(121, n));
            JumperMeasurement m = Measured(1, Unit(121, n));
            m.FrameStats.Add(new JumperFrameStat
            {
                Index = 1, AnchorM = 11.1, ProminenceDb = 40.0, TemplateCosine = 0.52
            });
            m.FrameStats.Add(new JumperFrameStat
            {
                Index = 2, AnchorM = 11.1, ProminenceDb = 9.8, TemplateCosine = 0.35
            });
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, new[] { m });

            string path = Path.Combine(Path.GetTempPath(), "jumper-check-test.txt");
            try
            {
                JumperCheckReport.Write(path, binding, rows);
                string text = File.ReadAllText(path);
                int frameLines = 0;
                foreach (string line in text.Split('\n'))
                {
                    if (line.StartsWith("frame ", StringComparison.Ordinal)) frameLines++;
                }
                Check(ref failures, "检查报告：版本为 v2", text.Contains("# jumper-check v2"));
                Check(ref failures, "检查报告：逐帧行数量", frameLines == 2, frameLines.ToString(CultureInfo.InvariantCulture));
                Check(ref failures, "检查报告：逐帧显著度落盘", text.Contains("prom 9.8"));
                Check(ref failures, "检查报告：逐帧余弦落盘", text.Contains("cos 0.35"));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        /// <summary>平移搜索：同源向量错开 2 点时，平移打分应显著高于固定对齐。</summary>
        static void RunShift(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            var probe = new float[n];
            for (int i = 0; i < n; i++)
                probe[i] = (float)(Math.Sin(i * 0.9) + 0.4 * Math.Cos(i * 2.1));

            var shifted = new float[n];
            for (int i = 0; i < n; i++) shifted[i] = probe[(i + 2) % n];

            double plain = JumperFingerprint.Cosine(probe, shifted);
            double search = JumperFingerprint.ShiftedCosine(probe, shifted, cfg.MaxShift);
            Check(ref failures, "平移：错开 2 点时平移打分高于固定对齐",
                search > plain + 0.1 && Near(search, 1.0, 1e-3),
                plain.ToString("F3") + " → " + search.ToString("F3"));
            Check(ref failures, "平移：自身为 1",
                Near(JumperFingerprint.ShiftedCosine(probe, probe, cfg.MaxShift), 1.0, 1e-6));
            Check(ref failures, "平移：半径 0 退化为固定对齐",
                Near(JumperFingerprint.ShiftedCosine(probe, shifted, 0), plain, 1e-9));

            var binding = new JumperBinding { Config = cfg.Clone() };
            binding.Register(new JumperMeasurement
            {
                Port = 1, Vector = probe, Samples = 4, Repeatability = 0.9, FarM = 11.0
            }, null);
            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, new[] { Measured(1, shifted, 0.9) });
            Check(ref failures, "平移：错位 2 点的同源跳线仍判相符",
                rows[0].Verdict == JumperVerdict.Match, rows[0].VerdictText);
        }

        static void RunRepeatability(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            float[] a = Unit(41, cfg.Points);
            float[] b = Unit(42, cfg.Points);

            double repeat = JumperFingerprint.Repeatability(new[] { a, a, a, a }, cfg.MaxShift);
            Check(ref failures, "重复性：同向帧接近 1", Near(repeat, 1.0, 1e-6), repeat.ToString("F3"));

            double mixed = JumperFingerprint.Repeatability(new[] { a, b }, cfg.MaxShift);
            Check(ref failures, "重复性：两帧各占一半时为异向",
                !double.IsNaN(mixed) && mixed < 0.2, mixed.ToString("F3"));

            Check(ref failures, "重复性：单帧返回 NaN",
                double.IsNaN(JumperFingerprint.Repeatability(new[] { a }, cfg.MaxShift)));
        }

        static void RunThresholdAdvice(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            var measured = new[]
            {
                new JumperMeasurement { Port = 1, Vector = Unit(51, 256), Repeatability = 0.60 },
                new JumperMeasurement { Port = 2, Vector = Unit(52, 256), Repeatability = 0.50 },
                new JumperMeasurement { Port = 3, Vector = Unit(53, 256), Repeatability = 0.45 }
            };
            JumperThresholdAdvice advice = JumperFingerprint.AdviseThresholds(measured, cfg.MaxShift);

            Check(ref failures, "阈值：同源下限取各口最小值",
                Near(advice.GenuineFloor, 0.45, 1e-6), advice.GenuineFloor.ToString("F3"));
            Check(ref failures, "阈值：相似度下限 = 同源下限 − 0.10",
                Near(advice.MinSimilarity, 0.35, 1e-6), advice.MinSimilarity.ToString("F3"));
            Check(ref failures, "阈值：可辨口标记", advice.Separable);
            Check(ref failures, "阈值：裕量下限为正", advice.MinMargin >= 0.05);

            var noRepeat = new[]
            {
                new JumperMeasurement { Port = 1, Vector = Unit(61, 256) },
                new JumperMeasurement { Port = 2, Vector = Unit(62, 256) }
            };
            JumperThresholdAdvice blind = JumperFingerprint.AdviseThresholds(noRepeat, cfg.MaxShift);
            Check(ref failures, "阈值：无重复性数据时判为不可辨", !blind.Separable);
        }

        /// <summary>编号规则：J- + 六位注册日期（yyMMdd）+ 两位当日序号。</summary>
        static void RunIdFormat(ref int failures)
        {
            string prefix = "J-" + DateTime.Now.ToString("yyMMdd", CultureInfo.InvariantCulture);
            JumperFingerprintConfig cfg = SmallConfig();
            JumperBinding binding = BuildBinding(cfg, Unit(111, cfg.Points), Unit(112, cfg.Points), Unit(113, cfg.Points));

            Check(ref failures, "编号：日期戳 + 两位当日序号",
                binding.Registry[0].Id == prefix + "01" && binding.Registry[2].Id == prefix + "03",
                binding.Registry[0].Id + " / " + binding.Registry[2].Id);

            // 库里已有别的日期的编号时，当日序号仍从 01 起算，不跨日累加
            binding.Registry.Add(new JumperRecord
            {
                Id = "J-20123199",
                Samples = { new JumperSample { Vector = Unit(114, cfg.Points) } }
            });
            Check(ref failures, "编号：不跨日累计", binding.NextId() == prefix + "04", binding.NextId());
        }

        static void RunAnchorAndExtract(ref int failures)
        {
            var levels = new double[4000];
            for (int i = 0; i < levels.Length; i++)
            {
                levels[i] = -120.0 + 3.0 * Math.Sin(i * 0.01) + Math.Cos(i * 0.003);
            }
            levels[2000] = -60.0;

            Check(ref failures, "锚点：区间内取最大",
                JumperFingerprint.FindAnchorRow(levels, 1500, 2500) == 2000);
            Check(ref failures, "锚点：空区间返回 -1",
                JumperFingerprint.FindAnchorRow(levels, 800, 800) == -1);

            JumperFingerprintConfig cfg = SmallConfig();
            float[] v = JumperFingerprint.Extract(levels, 2000, cfg);
            Check(ref failures, "提取：非空且长度等于 Points", v != null && v.Length == cfg.Points);

            if (v != null)
            {
                double mean = 0.0, variance = 0.0;
                for (int i = 0; i < v.Length; i++) mean += v[i];
                mean /= v.Length;
                for (int i = 0; i < v.Length; i++)
                {
                    double d = v[i] - mean;
                    variance += d * d;
                }
                double sd = Math.Sqrt(variance / v.Length);
                Check(ref failures, "提取：去均值", Math.Abs(mean) < 1e-4);
                Check(ref failures, "提取：单位方差", Math.Abs(sd - 1.0) < 1e-3);
            }

            levels[1000] = double.NaN;
            Check(ref failures, "提取：段内出现 NaN 时返回 null",
                JumperFingerprint.Extract(levels, 2000, cfg) == null);
        }

        /// <summary>
        /// 去慢变：两段共享同一细纹波、只有慢变成分不同时，开窗后应比不开窗更像。
        /// 跨会话漂移正是这种「细纹波不变、慢变整体偏移」的形态。
        /// </summary>
        static void RunDetrend(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.Points = 512;
            cfg.DetrendWindow = 0;

            const int anchor = 2000;
            var levels1 = new double[4000];
            var levels2 = new double[4000];
            for (int i = 0; i < levels1.Length; i++)
            {
                levels1[i] = -80.0;
                levels2[i] = -80.0;
            }
            levels1[anchor] = -30.0;
            levels2[anchor] = -30.0;

            int start = anchor - (int)Math.Round(0.20 / cfg.PitchM);
            int end = anchor - (int)Math.Round(0.02 / cfg.PitchM);
            var rng = new Random(17);
            for (int i = start; i < end; i++)
            {
                double fine = rng.NextDouble() - 0.5;
                double slow1 = 3.0 * Math.Sin((i - start) * 2.0 * Math.PI / 216.0);
                double slow2 = 3.0 * Math.Sin((i - start) * 2.0 * Math.PI / 216.0 + 1.6);
                levels1[i] = -80.0 + fine + slow1;
                levels2[i] = -80.0 + fine + slow2;
            }

            float[] a0 = JumperFingerprint.Extract(levels1, anchor, cfg);
            float[] b0 = JumperFingerprint.Extract(levels2, anchor, cfg);
            cfg.DetrendWindow = 4;
            float[] a4 = JumperFingerprint.Extract(levels1, anchor, cfg);
            float[] b4 = JumperFingerprint.Extract(levels2, anchor, cfg);

            double cos0 = JumperFingerprint.Cosine(a0, b0);
            double cos4 = JumperFingerprint.Cosine(a4, b4);
            Check(ref failures, "去慢变：抑制只存在于慢变上的差异",
                cos4 > cos0 + 0.10, cos0.ToString("F3") + " → " + cos4.ToString("F3"));
            Check(ref failures, "去慢变：细纹波一致时高度相似",
                cos4 > 0.90, cos4.ToString("F3"));

            cfg.DetrendWindow = 0;
            float[] again = JumperFingerprint.Extract(levels1, anchor, cfg);
            Check(ref failures, "去慢变：窗长 0 与关闭等价",
                Near(JumperFingerprint.Cosine(again, a0), 1.0, 1e-6));
        }

        static void RunCosineAndAverage(ref int failures)
        {
            float[] v = Unit(1, 256);
            var negated = new float[v.Length];
            for (int i = 0; i < v.Length; i++) negated[i] = -v[i];

            Check(ref failures, "余弦：自身为 1", Near(JumperFingerprint.Cosine(v, v), 1.0, 1e-6));
            Check(ref failures, "余弦：反向量为 -1", Near(JumperFingerprint.Cosine(v, negated), -1.0, 1e-6));
            Check(ref failures, "余弦：长度不等返回 NaN",
                double.IsNaN(JumperFingerprint.Cosine(v, new float[8])));

            float[] averaged = JumperFingerprint.Average(new[] { v, ZeroMean(v) });
            float[] expected = ZeroMean(v);
            Check(ref failures, "平均：同向合并后仍与自身一致",
                averaged != null && Near(JumperFingerprint.Cosine(averaged, expected), 1.0, 1e-6));
            Check(ref failures, "平均：空集合返回 null", JumperFingerprint.Average(new float[0][]) == null);
        }

        static float[] ZeroMean(float[] v)
        {
            double mean = 0.0;
            for (int i = 0; i < v.Length; i++) mean += v[i];
            mean /= v.Length;
            var result = new float[v.Length];
            for (int i = 0; i < v.Length; i++) result[i] = (float)(v[i] - mean);
            return result;
        }

        static void RunStoreRoundTrip(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.MaxShift = 3;
            var binding = new JumperBinding
            {
                CreatedUtc = "2026-11-13T08:00:00.0000000Z",
                Config = cfg.Clone()
            };
            JumperRecord first = binding.Register(new JumperMeasurement
            {
                Port = 1, FarM = 11.1413, Samples = 4, Repeatability = 0.31, Vector = Unit(11, cfg.Points)
            }, "1m 蓝标");
            binding.AppendSample(first.Id, new JumperMeasurement
            {
                Port = 1, FarM = 11.1402, Samples = 4, Repeatability = 0.33, Vector = Unit(13, cfg.Points)
            });
            binding.Register(new JumperMeasurement
            {
                Port = 2, FarM = 12.0931, Samples = 4, Vector = Unit(12, cfg.Points)
            }, null);
            string secondId = binding.Registry[1].Id;

            string path = Path.Combine(Path.GetTempPath(), "jumper_binding_test.txt");
            try
            {
                JumperBindingStore.Save(path, binding);
                JumperBinding loaded = JumperBindingStore.Load(path);

                Check(ref failures, "台账文件：跳线数往返", loaded.Registry.Count == 2);
                Check(ref failures, "台账文件：输入通道往返", loaded.Config.InputChannel == cfg.InputChannel);
                Check(ref failures, "台账文件：点距往返", Near(loaded.Config.PitchM, cfg.PitchM, 1e-12));
                Check(ref failures, "台账文件：平移半径往返", loaded.Config.MaxShift == cfg.MaxShift,
                    loaded.Config.MaxShift.ToString(CultureInfo.InvariantCulture));
                Check(ref failures, "台账文件：去慢变窗长往返",
                    loaded.Config.DetrendWindow == cfg.DetrendWindow,
                    loaded.Config.DetrendWindow.ToString(CultureInfo.InvariantCulture));

                JumperRecord r1 = loaded.FindRecord(first.Id);
                Check(ref failures, "台账文件：多模板往返", r1 != null && r1.Samples.Count == 2);
                Check(ref failures, "台账文件：备注往返", r1 != null && r1.Label == "1m 蓝标",
                    r1 == null ? "null" : r1.Label);
                Check(ref failures, "台账文件：远端位置往返",
                    r1 != null && Near(r1.Samples[0].FarM, 11.1413, 1e-6));
                Check(ref failures, "台账文件：向量往返无失真",
                    r1 != null && Near(JumperFingerprint.Cosine(r1.Samples[0].Vector, first.Samples[0].Vector), 1.0, 1e-6));
                Check(ref failures, "台账文件：工况表往返",
                    loaded.InstalledAt(1) == first.Id && loaded.InstalledAt(2) == secondId && loaded.InstalledAt(3) == null);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        /// <summary>
        /// v2 台账没有 detrend 行：加载时按 W=0 还原，日常检查可直接沿用，不必重新注册。
        /// </summary>
        static void RunLegacyV2Load(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            cfg.DetrendWindow = 4;
            var binding = new JumperBinding { Config = cfg.Clone() };
            binding.Register(new JumperMeasurement
            {
                Port = 1, FarM = 11.0, Samples = 8, Vector = Unit(141, cfg.Points)
            }, null);

            string path = Path.Combine(Path.GetTempPath(), "jumper_binding_v2_test.txt");
            try
            {
                JumperBindingStore.Save(path, binding);
                var kept = new List<string>();
                foreach (string line in File.ReadAllLines(path))
                {
                    if (line.StartsWith("detrend ", StringComparison.Ordinal)) continue;
                    kept.Add(kept.Count == 0 ? "# jumper-binding v2" : line);
                }
                File.WriteAllLines(path, kept.ToArray());

                JumperBinding loaded = JumperBindingStore.Load(path);
                Check(ref failures, "旧台账：v2 按 W=0 还原", loaded.Config.DetrendWindow == 0,
                    loaded.Config.DetrendWindow.ToString(CultureInfo.InvariantCulture));
                Check(ref failures, "旧台账：标记为未去慢变口径", loaded.LegacyWithoutDetrend);
                Check(ref failures, "旧台账：跳线仍可读", loaded.Registry.Count == 1);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        static void RunCompare(ref int failures)
        {
            JumperFingerprintConfig cfg = SmallConfig();
            int n = cfg.Points;
            float[] t1 = Unit(21, n);
            float[] t2 = Unit(22, n);
            JumperBinding binding = BuildBinding(cfg, t1, t2, Unit(23, n));

            var measured = new[]
            {
                Measured(1, t1),
                Measured(3, t2),
                Measured(5, Unit(25, n))
            };

            JumperCheckRow[] rows = JumperFingerprint.Compare(binding, measured);
            Check(ref failures, "判定：本口相符", rows[0].Verdict == JumperVerdict.Match, rows[0].VerdictText);
            Check(ref failures, "判定：串口判为不符", rows[1].Verdict == JumperVerdict.Mismatch, rows[1].VerdictText);
            Check(ref failures, "判定：不符时指出装的是哪根",
                rows[1].BestId == binding.Registry[1].Id && rows[1].BestPort == 2,
                rows[1].BestId + " @" + rows[1].BestPort);
            Check(ref failures, "判定：未登记口且无匹配判为未登记", rows[2].Verdict == JumperVerdict.Missing);
            Check(ref failures, "判定：相符时裕量非负", rows[0].Margin >= -1e-9);
        }
    }
}
