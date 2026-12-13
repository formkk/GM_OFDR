using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Detection.Core;
using Detection.Core.Puf;

namespace Detection.Tests
{
    /// <summary>
    /// 跳线 PUF 校验：C# 编码器与 Python（PyTorch）在夹具上的嵌入/原型分数一致性，
    /// 以及窗口提取与三态判定的最小闭环。使用已导出的 puf_apc_v1.json 与 puf_validation.json。
    /// </summary>
    internal static class PufValidationTests
    {
        static void Check(ref int failures, string name, bool ok, string detail = null)
        {
            if (!ok)
            {
                failures++;
                Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " :: " + detail));
            }
        }

        public static void Run(ref int failures)
        {
            string modelPath = Resolve("puf_apc_v1.json", "products/detection/config/puf_apc_v1.json");
            string fixturePath = Resolve("puf_validation.json", "tests/fixtures/gmix/puf_validation.json");
            Check(ref failures, "PUF 模型 puf_apc_v1.json 存在", modelPath != null);
            Check(ref failures, "PUF 夹具 puf_validation.json 存在", fixturePath != null);
            if (modelPath == null || fixturePath == null) return;

            PufModel model = PufModel.Load(modelPath);
            var encoder = new PufEncoder(model);
            Check(ref failures, "PUF 模型维度 64", model.Dim == 64, "实际 " + model.Dim);
            Check(ref failures, "PUF 模型输入 2048 点", model.InputPoints == 2048);
            Check(ref failures, "PUF 模型 8 个原型", model.Prototypes.Length == 8);
            Check(ref failures, "PUF 阈值约 0.9137", Math.Abs(model.Threshold - 0.913707) < 1e-6,
                model.Threshold.ToString("F6", CultureInfo.InvariantCulture));

            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath)))
            {
                JsonElement root = doc.RootElement;
                JsonElement windowsJson = root.GetProperty("windows_base64");
                var windows = new float[windowsJson.GetArrayLength()][];
                for (int i = 0; i < windows.Length; i++)
                {
                    windows[i] = DecodeFloat32(windowsJson[i].GetString(), 2048);
                }
                float[] expectedEmbedding = DecodeFloat32(root.GetProperty("embedding_base64").GetString(), 64);
                JsonElement scoresJson = root.GetProperty("scores");
                var expectedScores = new double[scoresJson.GetArrayLength()];
                for (int i = 0; i < expectedScores.Length; i++) expectedScores[i] = scoresJson[i].GetDouble();

                Check(ref failures, "PUF 夹具 4 个窗口", windows.Length == 4, "实际 " + windows.Length);

                float[] actual = encoder.Encode(windows[0]);
                double cosine = 0;
                double maxAbs = 0;
                for (int i = 0; i < 64; i++)
                {
                    cosine += actual[i] * (double)expectedEmbedding[i];
                    maxAbs = Math.Max(maxAbs, Math.Abs(actual[i] - expectedEmbedding[i]));
                }
                Check(ref failures, "PUF 嵌入与 Python 余弦 > 0.9999", cosine > 0.9999,
                    cosine.ToString("F8", CultureInfo.InvariantCulture));
                Check(ref failures, "PUF 嵌入最大绝对误差 < 1e-4", maxAbs < 1e-4,
                    maxAbs.ToString("E3", CultureInfo.InvariantCulture));
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "PUF 一致性：嵌入余弦 {0:F8}，最大绝对误差 {1:E3}，θ={2:F6}",
                    cosine, maxAbs, model.Threshold));

                for (int id = 0; id < model.Prototypes.Length; id++)
                {
                    double score = 0;
                    for (int i = 0; i < 64; i++) score += actual[i] * (double)model.Prototypes[id][i];
                    double diff = Math.Abs(score - expectedScores[id]);
                    Check(ref failures, "PUF 原型 " + model.Ids[id] + " 分数误差 < 1e-3", diff < 1e-3,
                        diff.ToString("E3", CultureInfo.InvariantCulture));
                }

                var evaluator = new PufEvaluator(model, encoder);
                double[] routeScores = evaluator.ScoreRoute(windows);
                Check(ref failures, "PUF 路由打分 8 个身份", routeScores.Length == 8);

                var fourRoutes = new List<float[][]>();
                for (int i = 0; i < PufEvaluator.MinRoutes; i++) fourRoutes.Add(windows);
                PufOutResult result = evaluator.Evaluate(1, fourRoutes);
                Check(ref failures, "PUF 4 路由可判定", result.Determined);
                Check(ref failures, "PUF 最佳分数与单路由一致",
                    Math.Abs(result.BestScore - routeScores[result.BestIndex]) < 1e-9,
                    result.BestScore.ToString("F6", CultureInfo.InvariantCulture));
                Check(ref failures, "PUF 详情含身份与阈值",
                    result.Detail.Contains(model.Ids[result.BestIndex]) && result.Detail.Contains("θ="));

                var threeRoutes = new List<float[][]>();
                for (int i = 0; i < PufEvaluator.MinRoutes - 1; i++) threeRoutes.Add(windows);
                PufOutResult insufficient = evaluator.Evaluate(1, threeRoutes);
                Check(ref failures, "PUF 3 路由不可判定", !insufficient.Determined
                    && insufficient.State.StartsWith("不可判定", StringComparison.Ordinal), insufficient.State);
            }

            RunWindowExtractor(ref failures, model, encoder);
            RunRawModel(ref failures);
            RunRawConditionModel(ref failures);
            RunRawFailurePaths(ref failures);
            RunRawPerformance(ref failures);
            Console.WriteLine("PASS 跳线 PUF（C# 嵌入/原型/窗口/三态）");
        }

        static void RunWindowExtractor(ref int failures, PufModel model, PufEncoder encoder)
        {
            YinXun2ReferenceCalibration calibration = YinXun2Fixtures.Calibration();
            double[] axis;
            double[] levels;
            YinXun2Fixtures.FillSynthetic(calibration, out axis, out levels);
            // 合成帧背景是常量，补一点确定性高频起伏，模拟真实噪声底，避免窗口方差为 0。
            for (int i = 0; i < levels.Length; i++) levels[i] += 0.1 * Math.Sin(i * 0.37);

            string failure;
            float[][] windows = PufWindowExtractor.Extract(levels, 0.0, calibration.YinXunPitchM,
                calibration, out failure);
            Check(ref failures, "PUF 窗口提取 4 窗", windows != null && windows.Length == 4, failure);
            if (windows == null) return;

            bool allSized = true;
            bool allNormalized = true;
            for (int w = 0; w < windows.Length; w++)
            {
                if (windows[w].Length != 2048) allSized = false;
                double mean = 0;
                double variance = 0;
                for (int i = 0; i < windows[w].Length; i++) mean += windows[w][i];
                mean /= windows[w].Length;
                for (int i = 0; i < windows[w].Length; i++)
                {
                    double d = windows[w][i] - mean;
                    variance += d * d;
                }
                variance /= windows[w].Length;
                if (Math.Abs(mean) > 1e-4 || Math.Abs(variance - 1.0) > 1e-3) allNormalized = false;
            }
            Check(ref failures, "PUF 窗口长度 2048", allSized);
            Check(ref failures, "PUF 窗口零均值单位方差", allNormalized);

            float[][] noOverlap = PufWindowExtractor.ExtractNoOverlap(levels, 0.0,
                calibration.YinXunPitchM, calibration, out failure);
            Check(ref failures, "PUF 0% 窗口非空", noOverlap != null && noOverlap.Length >= 1, failure);
            if (noOverlap != null)
            {
                bool noOverlapSized = true;
                for (int w = 0; w < noOverlap.Length; w++)
                {
                    if (noOverlap[w].Length != 2048) noOverlapSized = false;
                }
                Check(ref failures, "PUF 0% 窗口长度 2048", noOverlapSized);
            }

            float[] embedding = encoder.Encode(windows[0]);
            double norm = 0;
            for (int i = 0; i < embedding.Length; i++) norm += embedding[i] * (double)embedding[i];
            Check(ref failures, "PUF 嵌入单位长度", Math.Abs(Math.Sqrt(norm) - 1.0) < 1e-5,
                Math.Sqrt(norm).ToString("F6", CultureInfo.InvariantCulture));
        }

        static void RunRawModel(ref int failures)
        {
            string path = Resolve("puf_apc_raw_v1.json", "products/detection/config/puf_apc_raw_v1.json");
            Check(ref failures, "raw PUF 模型存在", path != null);
            if (path == null) return;

            PufRawModel model;
            try
            {
                model = PufRawModel.Load(path);
            }
            catch (Exception ex)
            {
                Check(ref failures, "raw PUF 模型加载", false, ex.Message);
                return;
            }

            Check(ref failures, "raw PUF 身份数 8", model.Ids.Length == 8);
            Check(ref failures, "raw PUF patches=8", model.Patches == 8);
            Check(ref failures, "raw PUF patch_points=256", model.PatchPoints == 256);
            Check(ref failures, "raw PUF 原型维度", model.Prototypes.Length == 8
                && model.Prototypes[0].Length == model.Patches * model.PatchPoints);

            YinXun2ReferenceCalibration calibration = YinXun2Fixtures.Calibration();
            double[] axis;
            double[] levels;
            YinXun2Fixtures.FillSynthetic(calibration, out axis, out levels);
            for (int i = 0; i < levels.Length; i++) levels[i] += 0.1 * Math.Sin(i * 0.37);

            string failure;
            float[][] baseWindows = PufWindowExtractor.ExtractNoOverlap(levels, 0.0,
                calibration.YinXunPitchM, calibration, out failure);
            Check(ref failures, "raw PUF 0% 窗非空", baseWindows != null && baseWindows.Length > 0, failure);
            if (baseWindows == null) return;

            var windows = new List<float[]>();
            for (int repeat = 0; repeat < 4; repeat++)
            {
                for (int w = 0; w < baseWindows.Length; w++) windows.Add(baseWindows[w]);
            }
            Check(ref failures, "raw PUF 每路由窗数 >= 4",
                windows.Count >= PufRawEvaluator.MinWindowsPerRoute);

            var evaluator = new PufRawEvaluator(model);
            double[] scores = evaluator.ScoreRoute(windows.ToArray());
            Check(ref failures, "raw PUF 单路由分数", scores != null && scores.Length == 8);
            if (scores == null) return;

            var routes = new List<float[][]>();
            for (int r = 0; r < PufRawEvaluator.MinRoutes; r++) routes.Add(windows.ToArray());
            PufOutResult result = evaluator.Evaluate(1, routes);
            Check(ref failures, "raw PUF 四路由可判定", result.Determined);
            Check(ref failures, "raw PUF 状态非空", !string.IsNullOrEmpty(result.State));

            string fixturePath = Resolve("puf_raw_validation.json",
                "tests/fixtures/gmix/puf_raw_validation.json");
            Check(ref failures, "raw PUF 夹具存在", fixturePath != null);
            if (fixturePath == null) return;

            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath)))
            {
                JsonElement root = doc.RootElement;
                JsonElement windowsJson = root.GetProperty("windows_base64");
                var fixtureWindows = new float[windowsJson.GetArrayLength()][];
                for (int i = 0; i < fixtureWindows.Length; i++)
                    fixtureWindows[i] = DecodeFloat32(windowsJson[i].GetString(), 2048);
                Check(ref failures, "raw PUF 夹具 4 窗", fixtureWindows.Length == 4);

                JsonElement scoresJson = root.GetProperty("scores");
                double[] actual = evaluator.ScoreRoute(fixtureWindows);
                Check(ref failures, "raw PUF 夹具分数长度",
                    actual != null && actual.Length == scoresJson.GetArrayLength());
                if (actual != null)
                {
                    double maxAbs = 0;
                    int count = Math.Min(actual.Length, scoresJson.GetArrayLength());
                    for (int i = 0; i < count; i++)
                    {
                        maxAbs = Math.Max(maxAbs,
                            Math.Abs(actual[i] - scoresJson[i].GetDouble()));
                    }
                    Check(ref failures, "raw PUF C#/Python 分数一致", maxAbs < 1e-6,
                        maxAbs.ToString("E3", CultureInfo.InvariantCulture));
                }
            }
        }

        static void RunRawConditionModel(ref int failures)
        {
            string globalA = EncodeFloat32(new float[]
                { 0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f, -0.5f });
            string globalB = EncodeFloat32(new float[]
                { 0.5f, 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, -0.5f });
            string condA = EncodeFloat32(new float[]
                { 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f });

            float[] windowA = { 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f };
            float[] windowB = { 0.5f, 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, -0.5f };
            var windowsA = new[] { windowA, windowA, windowA, windowA };
            var windowsB = new[] { windowB, windowB, windowB, windowB };

            PufRawModel v2;
            try
            {
                v2 = PufRawModel.Parse(BuildRawConditionModel(globalA, globalB, condA, true));
            }
            catch (Exception ex)
            {
                Check(ref failures, "raw v2 模型解析", false, ex.Message);
                return;
            }

            Check(ref failures, "raw v2 schema", v2.SchemaVersion == 2);
            Check(ref failures, "raw v2 条件键", v2.ConditionKeys.Length == 1
                && v2.ConditionKeys[0] == "in:1");

            var evaluator = new PufRawEvaluator(v2);
            double[] globalScoreA = evaluator.ScoreRoute(windowsA);
            double[] condScoreA = evaluator.ScoreRoute(windowsA, "in:1");
            Check(ref failures, "raw v2 条件命中", condScoreA[0] > 0.99 && globalScoreA[0] < 0.01,
                string.Format(CultureInfo.InvariantCulture, "cond={0:F4}, global={1:F4}",
                    condScoreA[0], globalScoreA[0]));

            double[] globalScoreB = evaluator.ScoreRoute(windowsB);
            double[] fallbackScoreB = evaluator.ScoreRoute(windowsB, "in:1");
            Check(ref failures, "raw v2 缺身份回退全局",
                Math.Abs(fallbackScoreB[1] - globalScoreB[1]) < 1e-9);

            double[] unknown = evaluator.ScoreRoute(windowsA, "in:99");
            Check(ref failures, "raw v2 未知条件回退全局",
                Math.Abs(unknown[0] - globalScoreA[0]) < 1e-9);

            var routes = new List<float[][]>();
            var keys = new List<string>();
            for (int r = 0; r < PufRawEvaluator.MinRoutes; r++)
            {
                routes.Add(windowsA);
                keys.Add("in:1");
            }
            PufOutResult result = evaluator.Evaluate(1, routes, keys);
            Check(ref failures, "raw v2 条件判决",
                result.Determined && result.BestIndex == 0 && result.State == "相符", result.State);

            PufRawModel v1;
            try
            {
                v1 = PufRawModel.Parse(BuildRawConditionModel(globalA, globalB, condA, false));
            }
            catch (Exception ex)
            {
                Check(ref failures, "raw v1 兼容解析", false, ex.Message);
                return;
            }
            Check(ref failures, "raw v1 兼容",
                v1.SchemaVersion == 1 && v1.ConditionKeys.Length == 0);
            Check(ref failures, "raw v1 全局打分",
                Math.Abs(new PufRawEvaluator(v1).ScoreRoute(windowsA)[0] - globalScoreA[0]) < 1e-9);

            bool v1Rejected = false;
            try
            {
                PufRawModel.Parse(BuildRawConditionModel(globalA, globalB, condA, true)
                    .Replace("\"schema_version\":2,", string.Empty));
            }
            catch (InvalidDataException)
            {
                v1Rejected = true;
            }
            Check(ref failures, "raw v1 拒绝 conditions", v1Rejected);

            bool badConditionRejected = false;
            try
            {
                PufRawModel.Parse(BuildRawConditionModel(globalA, globalB,
                    EncodeFloat32(new float[] { 1f }), true));
            }
            catch (InvalidDataException)
            {
                badConditionRejected = true;
            }
            Check(ref failures, "raw v2 条件原型长度校验", badConditionRejected);
        }

        static void RunRawFailurePaths(ref int failures)
        {
            string globalA = EncodeFloat32(new float[]
                { 0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f, -0.5f });
            string globalB = EncodeFloat32(new float[]
                { 0.5f, 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, -0.5f });
            string condA = EncodeFloat32(new float[]
                { 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f });
            string baseJson = BuildRawConditionModel(globalA, globalB, condA, true);
            PufRawModel model = PufRawModel.Parse(baseJson);
            var evaluator = new PufRawEvaluator(model);
            var window = new float[]
                { 0.5f, -0.5f, -0.5f, 0.5f, -0.5f, 0.5f, 0.5f, -0.5f };
            var threeWindows = new[] { window, window, window };

            Check(ref failures, "raw 少于 4 窗返回 null",
                evaluator.ScoreRoute(threeWindows) == null);

            var threeRoutes = new List<float[][]> { threeWindows, threeWindows, threeWindows };
            PufOutResult result = evaluator.Evaluate(1, threeRoutes);
            Check(ref failures, "raw 少于 4 路由不可判定",
                !result.Determined && result.State.StartsWith("不可判定", StringComparison.Ordinal));

            bool keyMismatch = false;
            try
            {
                var fourRoutes = new List<float[][]>
                    { threeWindows, threeWindows, threeWindows, threeWindows };
                evaluator.Evaluate(1, fourRoutes, new List<string> { "in:1" });
            }
            catch (ArgumentException)
            {
                keyMismatch = true;
            }
            Check(ref failures, "raw conditionKeys 数量校验", keyMismatch);

            bool badPatches = false;
            try
            {
                PufRawModel.Parse(baseJson.Replace("\"patches\":2", "\"patches\":3"));
            }
            catch (InvalidDataException)
            {
                badPatches = true;
            }
            Check(ref failures, "raw patches 维度校验", badPatches);

            const string anchors =
                "\"anchors\":{\"p8\":[10.8,12.75],\"p7\":[9.75,10.55],"
                + "\"guard_mm\":5.0,\"near_guard_mm\":5.0,\"points\":8,"
                + "\"window_mode\":\"non_overlap\"},";
            bool badAnchors = false;
            try
            {
                PufRawModel.Parse(baseJson.Replace(anchors, string.Empty));
            }
            catch (InvalidDataException)
            {
                badAnchors = true;
            }
            Check(ref failures, "raw anchors 缺失校验", badAnchors);
        }

        static void RunRawPerformance(ref int failures)
        {
            string path = Resolve("puf_apc_raw_v1.json", "products/detection/config/puf_apc_raw_v1.json");
            Check(ref failures, "raw 性能模型存在", path != null);
            if (path == null) return;

            PufRawModel model = PufRawModel.Load(path);
            var evaluator = new PufRawEvaluator(model);
            var rng = new Random(20261209);
            var routes = new List<float[][]>();
            for (int r = 0; r < 8; r++)
            {
                var windows = new List<float[]>();
                for (int w = 0; w < 16; w++)
                {
                    var values = new float[2048];
                    for (int i = 0; i < values.Length; i++)
                        values[i] = (float)(rng.NextDouble() * 2.0 - 1.0);
                    windows.Add(values);
                }
                routes.Add(windows.ToArray());
            }

            evaluator.Evaluate(1, routes); // warm-up
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long before = GC.GetAllocatedBytesForCurrentThread();
            PufOutResult result = null;
            const int iterations = 10;
            for (int i = 0; i < iterations; i++)
            {
                for (int outChannel = 1; outChannel <= 8; outChannel++)
                    result = evaluator.Evaluate(outChannel, routes);
            }
            watch.Stop();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            double perBatchMs = watch.Elapsed.TotalMilliseconds / iterations;
            double perBatchMb = allocated / 1024.0 / 1024.0 / iterations;

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "PUF raw 性能：64 路等价 {0:F1} ms/批，分配 {1:F1} MB/批（结果 {2}）",
                perBatchMs, perBatchMb, result != null ? result.State : "null"));
            Check(ref failures, "raw PUF 性能预算",
                perBatchMs < 5000.0 && perBatchMb < 200.0,
                perBatchMs.ToString("F1", CultureInfo.InvariantCulture) + " ms, "
                + perBatchMb.ToString("F1", CultureInfo.InvariantCulture) + " MB");
        }

        static string BuildRawConditionModel(string globalA, string globalB, string condA,
            bool withConditions)
        {
            string json = "{"
                + "\"version\":\"" + (withConditions ? "puf_raw_test_v2" : "puf_raw_test_v1") + "\","
                + "\"representation\":\"raw_patch\","
                + "\"input_points\":8,"
                + "\"patch_points\":4,"
                + "\"patches\":2,"
                + "\"threshold\":0.5,"
                + "\"sample_n\":4,"
                + "\"calibration\":\"unit-test\","
                + "\"ids\":[\"L-01\",\"L-02\"],"
                + "\"anchors\":{\"p8\":[10.8,12.75],\"p7\":[9.75,10.55],"
                + "\"guard_mm\":5.0,\"near_guard_mm\":5.0,\"points\":8,"
                + "\"window_mode\":\"non_overlap\"},"
                + "\"prototypes\":[\"" + globalA + "\",\"" + globalB + "\"]";
            if (withConditions)
            {
                json += ",\"schema_version\":2,"
                    + "\"conditions\":{\"in:1\":{\"ids\":[\"L-01\"],"
                    + "\"prototypes\":[\"" + condA + "\"]}}";
            }
            return json + "}";
        }

        static string EncodeFloat32(float[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            return Convert.ToBase64String(bytes);
        }

        static float[] DecodeFloat32(string base64, int expected)
        {
            byte[] bytes = Convert.FromBase64String(base64);
            if (bytes.Length != expected * 4)
                throw new InvalidDataException("base64 float32 长度 " + bytes.Length + "，期望 " + (expected * 4));
            var values = new float[expected];
            for (int i = 0; i < expected; i++)
            {
                values[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(
                    bytes.AsSpan(i * 4, 4));
            }
            return values;
        }

        static string Resolve(string fileName, string repoRelative)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string direct = Path.Combine(directory.FullName, fileName);
                if (File.Exists(direct)) return direct;
                string relative = Path.Combine(directory.FullName,
                    repoRelative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(relative)) return relative;
                directory = directory.Parent;
            }
            return null;
        }
    }
}
