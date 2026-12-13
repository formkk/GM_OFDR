using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using GmixLx.Core;
using GmixLx.Core.Puf;

namespace GmixLx.Tests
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
            string modelPath = Resolve("puf_apc_v1.json", "products/gmix-lx/config/puf_apc_v1.json");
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

            float[] embedding = encoder.Encode(windows[0]);
            double norm = 0;
            for (int i = 0; i < embedding.Length; i++) norm += embedding[i] * (double)embedding[i];
            Check(ref failures, "PUF 嵌入单位长度", Math.Abs(Math.Sqrt(norm) - 1.0) < 1e-5,
                Math.Sqrt(norm).ToString("F6", CultureInfo.InvariantCulture));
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
