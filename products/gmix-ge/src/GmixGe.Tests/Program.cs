using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using GmixGe.Core;
using GmixGe.Orchestration;
using GmixGe.Vendor;

namespace GmixGe.Tests
{
    /// <summary>
    /// GM-IX-GE 离线验证入口：SDK 适配器 / 曲线峰 / 峰事件后处理 / 参考标定 / config.txt / 曲线前处理。
    /// 不加载厂商 DLL，不访问设备与串口。
    /// </summary>
    internal static class Program
    {
        static int Main(string[] args)
        {
            int failures = 0;
            try
            {
                RunAbi(ref failures);
                RunErrorMapping(ref failures);
                RunSdkDirectory(ref failures);
                RunClient(ref failures);
                RunPeaks(ref failures);
                RunPeakEventFilter(ref failures);
                RunRoiMetrics(ref failures);
                RunAxisCheck(ref failures);
                RunFrameConsistency(ref failures);
                RunDeviceConfig(ref failures);
                RunCalibration(ref failures);
                RunPreparation(ref failures);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL: " + ex);
                return 2;
            }

            Console.WriteLine(failures == 0 ? "PASS gmix-ge core+vendor+orchestration" : "FAIL gmix-ge: " + failures);
            return failures == 0 ? 0 : 1;
        }

        // ---------- 常量与 ABI ----------

        static void RunAbi(ref int failures)
        {
            Check(ref failures, "常量：点数 160000", YinXun2ProtocolConstants.PointCount == 160000);
            Check(ref failures, "常量：点距与厂商一致",
                YinXun2ProtocolConstants.PitchM == 0.0004258363425773126);
            Check(ref failures, "常量：轴末端 68.133389 m",
                Math.Abs(YinXun2ProtocolConstants.MaxDistanceM - 68.133389) < 1e-5,
                YinXun2ProtocolConstants.MaxDistanceM.ToString("F9", CultureInfo.InvariantCulture));

            Check(ref failures, "ABI：OcsResult 56 字节", Marshal.SizeOf<YinXun2OcsResult>() == 56);
            Check(ref failures, "ABI：OcsPeakResult 48 字节", Marshal.SizeOf<YinXun2OcsPeakResult>() == 48);
            Check(ref failures, "ABI：OcsResultV4 88 字节", Marshal.SizeOf<YinXun2OcsResultV4>() == 88);
            Check(ref failures, "ABI：V4.PeakCount 偏移 56",
                Marshal.OffsetOf<YinXun2OcsResultV4>("PeakCount").ToInt64() == 56);
            Check(ref failures, "ABI：V4.Peaks 偏移 64",
                Marshal.OffsetOf<YinXun2OcsResultV4>("Peaks").ToInt64() == 64);
            Check(ref failures, "ABI：V4 平均与 ROI 状态字段连续",
                Marshal.OffsetOf<YinXun2OcsResultV4>("SpectrumAverageCount").ToInt64() == 72
                && Marshal.OffsetOf<YinXun2OcsResultV4>("SpectrumAverageReady").ToInt64() == 76
                && Marshal.OffsetOf<YinXun2OcsResultV4>("RoiIlStatus").ToInt64() == 80
                && Marshal.OffsetOf<YinXun2OcsResultV4>("RoiRlStatus").ToInt64() == 84);
        }

        // ---------- 错误映射 ----------

        static void RunErrorMapping(ref int failures)
        {
            Check(ref failures, "错误：0 → None", YinXun2Exception.Classify(0) == ErrorClass.None);
            Check(ref failures, "错误：−1 → Configuration", YinXun2Exception.Classify(-1) == ErrorClass.Configuration);
            Check(ref failures, "错误：−2 → Measurement", YinXun2Exception.Classify(-2) == ErrorClass.Measurement);
            Check(ref failures, "错误：−3 → Device", YinXun2Exception.Classify(-3) == ErrorClass.Device);
            Check(ref failures, "错误：未知 rc → Device", YinXun2Exception.Classify(-99) == ErrorClass.Device);

            YinXun2Exception captured = null;
            try { YinXun2Exception.ThrowIfFailed(-2, "ocs_acquire_measurement_v4", "光谱采集超时"); }
            catch (YinXun2Exception ex) { captured = ex; }
            Check(ref failures, "错误：抛出并带分类",
                captured != null && captured.ErrorClass == ErrorClass.Measurement);
            Check(ref failures, "错误：消息含操作名与厂商文本",
                captured != null
                && captured.Message.Contains("ocs_acquire_measurement_v4")
                && captured.Message.Contains("光谱采集超时"));
        }

        // ---------- SDK 目录 ----------

        static void RunSdkDirectory(ref int failures)
        {
            Check(ref failures, "SDK：空目录拒绝", Throws<YinXun2Exception>(
                delegate { YinXun2NativeApi.ResolveBinDirectory("  "); }));

            YinXun2Exception captured = null;
            try { YinXun2NativeApi.ResolveBinDirectory(@"C:\__ge_missing_sdk__"); }
            catch (YinXun2Exception ex) { captured = ex; }
            Check(ref failures, "SDK：缺失按配置错误上报",
                captured != null && captured.ErrorClass == ErrorClass.Configuration);
            Check(ref failures, "SDK：错误消息带期望文件名",
                captured != null && captured.Message.Contains(YinXun2ProtocolConstants.DllFileName));
        }

        // ---------- 客户端 ----------

        static void RunClient(ref int failures)
        {
            var fake = new FakeYinXun2Sdk();
            var client = new YinXun2Client(fake);

            Check(ref failures, "客户端：未打开时 Acquire 拒绝",
                Throws<YinXun2Exception>(delegate { client.Acquire(); }));
            Check(ref failures, "客户端：空 SDK 目录拒绝",
                Throws<ArgumentException>(delegate { client.Open(string.Empty); }));
            Check(ref failures, "客户端：m=0 拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { client.Open(@"C:\sdk", 0, 10); }));
            Check(ref failures, "客户端：n=0 拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { client.Open(@"C:\sdk", 1, 0); }));
            Check(ref failures, "客户端：非法参数未下发", fake.OpenCalls == 0);

            client.Open(@"C:\sdk");
            Check(ref failures, "客户端：默认 m=1 / n=4",
                fake.LastM == 1 && fake.LastN == 4 && client.IsOpen);

            Check(ref failures, "ROI：起点为负拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { client.SetAnalysisRoi(-1.0, 5.0); }));
            Check(ref failures, "ROI：start ≥ end 拒绝",
                Throws<ArgumentException>(delegate { client.SetAnalysisRoi(5.0, 5.0); }));
            Check(ref failures, "ROI：超出轴末端拒绝",
                Throws<ArgumentOutOfRangeException>(
                    delegate { client.SetAnalysisRoi(1.0, YinXun2ProtocolConstants.MaxDistanceM + 1.0); }));
            Check(ref failures, "ROI：非法值未下发", fake.RoiCalls == 0);

            client.SetAnalysisRoi(3.5, 12.0);
            Check(ref failures, "ROI：合法值透传",
                fake.RoiCalls == 1 && fake.LastRoiStart == 3.5 && fake.LastRoiEnd == 12.0);

            fake.Frames.Enqueue(NotReady(1));
            fake.Frames.Enqueue(NotReady(2));
            fake.Frames.Enqueue(Ready(3));
            YinXun2Measurement ready = client.AcquireReady(2000);
            Check(ref failures, "就绪帧：跳过中间帧",
                ready.AverageReady && ready.AverageCount == 3 && fake.AcquireCalls == 3);

            client.Dispose();
            Check(ref failures, "客户端：释放后关闭",
                !client.IsOpen && fake.CloseCalls == 1 && fake.DisposeCalls == 1);
        }

        static YinXun2Measurement Ready(uint count)
        {
            return new YinXun2Measurement
            {
                DistanceM = new[] { 0.0, 1.0 },
                LevelsDb = new[] { -100.0, -40.0 },
                AverageCount = count,
                AverageReady = true
            };
        }

        static YinXun2Measurement NotReady(uint count)
        {
            return new YinXun2Measurement { AverageCount = count, AverageReady = false };
        }

        // ---------- 找峰 ----------

        static void RunPeaks(ref int failures)
        {
            var values = new double[200];
            for (int i = 0; i < values.Length; i++) values[i] = -100.0;
            for (int i = 20; i <= 22; i++) values[i] = -40.0;
            for (int i = 60; i <= 62; i++) values[i] = -30.0;
            for (int i = 140; i <= 142; i++) values[i] = -45.0;

            List<CurvePeak> peaks = CurveMetrics.FindPeaks(values, -50.0, 2);
            Check(ref failures, "找峰：3 个过阈段", peaks.Count == 3, "实际 " + peaks.Count);
            if (peaks.Count == 3)
            {
                Check(ref failures, "找峰：峰 1 质心", Math.Abs(peaks[0].Centroid - 21) < 0.01);
                Check(ref failures, "找峰：峰 2 电平", Math.Abs(peaks[1].Db + 30) < 1e-9);
                Check(ref failures, "找峰：峰 3 位置", Math.Abs(peaks[2].Centroid - 141) < 0.01);
            }

            List<CurvePeak> none = CurveMetrics.FindPeaks(values, 0.0, 2);
            Check(ref failures, "找峰：阈值高于全部电平返回空", none.Count == 0);
        }

        // ---------- 距离轴校验 ----------

        static void RunAxisCheck(ref int failures)
        {
            string error;
            Check(ref failures, "轴校验：标准轴通过",
                CurveAxis.TryValidate(new[] { 0.0, 1.0, 2.0 }, 3, 1.0, 1e-6, out error));

            Check(ref failures, "轴校验：点数不符拒绝",
                !CurveAxis.TryValidate(new[] { 0.0, 1.0 }, 3, 1.0, 1e-6, out error)
                && error.Contains("点数"));

            Check(ref failures, "轴校验：步距被折算拒绝",
                !CurveAxis.TryValidate(new[] { 0.0, 1.02, 2.04 }, 3, 1.0, 1e-6, out error)
                && error.Contains("步距"));

            Check(ref failures, "轴校验：空轴拒绝",
                !CurveAxis.TryValidate(null, 3, 1.0, 1e-6, out error));

            Check(ref failures, "轴校验：真实步距常量通过",
                CurveAxis.TryValidate(
                    new[] { 0.0, YinXun2ProtocolConstants.PitchM, 2.0 * YinXun2ProtocolConstants.PitchM },
                    3, YinXun2ProtocolConstants.PitchM, 1e-6, out error));
        }

        // ---------- 帧间峰位一致性 ----------

        static void RunFrameConsistency(ref int failures)
        {
            double[] referencePositions = { 4.40, 11.00 };
            double[] referenceLevels = { -30.0, -55.0 };

            Check(ref failures, "帧一致性：峰位一致通过",
                FrameConsistency.Check(referencePositions, referenceLevels,
                    referencePositions, referenceLevels) == null);

            Check(ref failures, "帧一致性：0.1% 漂移通过",
                FrameConsistency.Check(referencePositions, referenceLevels,
                    new[] { 4.4044, 11.011 }, referenceLevels) == null);

            string error = FrameConsistency.Check(referencePositions, referenceLevels,
                new[] { 4.2576, 10.64 }, referenceLevels);
            Check(ref failures, "帧一致性：主峰整体缩放拒绝",
                error != null && error.Contains("主峰位置"), error);

            error = FrameConsistency.Check(referencePositions, referenceLevels,
                new[] { 4.40, 4.235, 11.00 }, new[] { -30.0, -34.0, -55.0 });
            Check(ref failures, "帧一致性：叠出错位副本拒绝",
                error != null && error.Contains("副本"), error);

            error = FrameConsistency.Check(referencePositions, referenceLevels,
                new[] { 4.40, 4.235, 11.00 }, new[] { -30.0, -45.0, -55.0 });
            Check(ref failures, "帧一致性：弱额外峰不误报", error == null, error);

            Check(ref failures, "帧一致性：无基准直接通过",
                FrameConsistency.Check(null, null, new[] { 4.40 }, new[] { -30.0 }) == null);
        }

        // ---------- ROI 汇总口径 ----------

        static void RunRoiMetrics(ref int failures)
        {
            double[] levels = { -10.0, -10.0, -20.0, -20.0 };
            double[] distance = { 0.0, 1.0, 2.0, 3.0 };

            double il;
            double rl;
            RoiMetrics.Compute(levels, distance, 0.0, 3.0, out il, out rl);
            // 4 点区间远短于默认 100 点窗口，窗口退化为 1 点：差值同样是 10 dB
            Check(ref failures, "ROI：IL 取段首尾窗口均值（区间过短退化为单点）",
                Math.Abs(il - 10.0) < 1e-9, "实际 " + il);
            // RL = 10log10(1e-1 + 1e-1 + 1e-2 + 1e-2) = 10log10(0.22)
            Check(ref failures, "ROI：RL 取段内线性功率积分",
                Math.Abs(rl - 10.0 * Math.Log10(0.22)) < 1e-6, "实际 " + rl);

            // 区间裁剪：[1,2] 只含第 2、3 点
            RoiMetrics.Compute(levels, distance, 1.0, 2.0, out il, out rl);
            Check(ref failures, "ROI：区间按距离裁剪",
                Math.Abs(il - 10.0) < 1e-9 && Math.Abs(rl - 10.0 * Math.Log10(0.11)) < 1e-6);

            // 非法区间返回 NaN
            RoiMetrics.Compute(levels, distance, 2.0, 2.0, out il, out rl);
            Check(ref failures, "ROI：起终点相等返回 NaN",
                double.IsNaN(il) && double.IsNaN(rl));

            // 前缀和路径与逐点积分一致
            double[] prefix = RoiMetrics.BuildPowerPrefix(levels);
            RoiMetrics.Compute(levels, distance, 0.0, 3.0, out il, out rl, prefix);
            Check(ref failures, "ROI：功率前缀和结果与逐点积分一致",
                Math.Abs(rl - 10.0 * Math.Log10(0.22)) < 1e-9);

            // 取样点数决定段首/段尾窗口：端点单点抖动不再直接影响 IL
            const double pitch = YinXun2ProtocolConstants.PitchM;
            var longLevels = new double[300];
            var longDistance = new double[300];
            for (int i = 0; i < longLevels.Length; i++)
            {
                longLevels[i] = i < 100 ? -10.0 : (i < 200 ? -50.0 : -20.0);
                longDistance[i] = i * pitch;
            }
            longLevels[0] = -100.0;
            longLevels[299] = -100.0;

            RoiMetrics.Compute(longLevels, longDistance, 0.0, longDistance[299], out il, out rl,
                null, null, 40);
            double head40 = (-100.0 + 39 * -10.0) / 40;
            double tail40 = (39 * -20.0 - 100.0) / 40;
            Check(ref failures, "ROI：取样点数 40 的段首/段尾均值",
                Math.Abs(il - (head40 - tail40)) < 1e-9,
                "实际 " + il + "，期望 " + (head40 - tail40));

            RoiMetrics.Compute(longLevels, longDistance, 0.0, longDistance[299], out il, out rl,
                null, null, 100);
            double head100 = (-100.0 + 99 * -10.0) / 100;
            double tail100 = (99 * -20.0 - 100.0) / 100;
            Check(ref failures, "ROI：取样点数 100 的段首/段尾均值",
                Math.Abs(il - (head100 - tail100)) < 1e-9,
                "实际 " + il + "，期望 " + (head100 - tail100));

            RoiMetrics.Compute(longLevels, longDistance, 0.0, longDistance[299], out il, out rl,
                null, null, 500);
            Check(ref failures, "ROI：取样点数超过 100 按 100 处理",
                Math.Abs(il - (head100 - tail100)) < 1e-9, "实际 " + il);

            // 取样点数 0：本地 IL 关闭（由上层改用厂商汇总值），RL 仍有效
            RoiMetrics.Compute(longLevels, longDistance, 0.0, longDistance[299], out il, out rl,
                null, null, 0);
            Check(ref failures, "ROI：取样点数 0 时本地 IL 返回 NaN", double.IsNaN(il) && !double.IsNaN(rl));

            // 段首/段尾窗口内检出峰：窗口整体向内跳过峰，不把连接器反射平均进段差
            var guardedLevels = new double[600];
            var guardedDistance = new double[600];
            for (int i = 0; i < guardedLevels.Length; i++)
            {
                guardedLevels[i] = i < 400 ? -40.0 : -50.0;
                guardedDistance[i] = i * pitch;
            }
            for (int i = 40; i <= 60; i++) guardedLevels[i] = -10.0;
            for (int i = 570; i <= 590; i++) guardedLevels[i] = -5.0;
            var guardedPeaks = new List<CurvePeak>
            {
                new CurvePeak { Index = 50, Centroid = 50, Db = -10, Width = 21 },
                new CurvePeak { Index = 580, Centroid = 580, Db = -5, Width = 21 }
            };
            RoiMetrics.Compute(guardedLevels, guardedDistance, 0.0, guardedDistance[599],
                out il, out rl, null, guardedPeaks);
            // 默认 100 点窗口：段首 [0,99] 避开峰覆盖 [35,65] 后从 66 起；段尾 [500,599] 避开 [565,595] 后到 564 止
            Check(ref failures, "ROI：段首/段尾窗口自动避开相邻峰",
                Math.Abs(il - 10.0) < 1e-9, "实际 " + il);

            // 避峰后干净区只有 24 点（<100 但 ≥10）：自动降级为 10 点，不把 286~299 的 -35 dB 混进来
            var degradedLevels = new double[600];
            var degradedDistance = new double[600];
            for (int i = 0; i < degradedLevels.Length; i++)
            {
                degradedLevels[i] = i < 400 ? -40.0 : -50.0;
                degradedDistance[i] = i * pitch;
            }
            for (int i = 25; i <= 275; i++) degradedLevels[i] = -10.0;
            for (int i = 286; i <= 299; i++) degradedLevels[i] = -35.0;
            var degradedPeaks = new List<CurvePeak>
            {
                new CurvePeak { Index = 150, Centroid = 150, Db = -10, Width = 240 }
            };
            RoiMetrics.Compute(degradedLevels, degradedDistance, 0.0, degradedDistance[599],
                out il, out rl, null, degradedPeaks);
            Check(ref failures, "ROI：干净区不足取样点数但 ≥10 点自动降级为 10 点",
                Math.Abs(il - 10.0) < 1e-9, "实际 " + il);

            // 干净区只剩 9 点：低于降级下限，IL 判不可用（NaN）
            var tinyLevels = new double[600];
            var tinyDistance = new double[600];
            for (int i = 0; i < tinyLevels.Length; i++)
            {
                tinyLevels[i] = -20.0;
                tinyDistance[i] = i * pitch;
            }
            var tinyPeaks = new List<CurvePeak>
            {
                new CurvePeak { Index = 145, Centroid = 145, Db = -5, Width = 280 }
            };
            RoiMetrics.Compute(tinyLevels, tinyDistance, 0.0, tinyDistance[599],
                out il, out rl, null, tinyPeaks);
            Check(ref failures, "ROI：干净区不足 10 点时 IL 返回 NaN",
                double.IsNaN(il) && !double.IsNaN(rl));

            // 干净区被峰占满：IL 判不可用（NaN），不做带峰平均的兜底
            var blockedLevels = new double[600];
            var blockedDistance = new double[600];
            for (int i = 0; i < blockedLevels.Length; i++)
            {
                blockedLevels[i] = -20.0;
                blockedDistance[i] = i * pitch;
            }
            var blockedPeaks = new List<CurvePeak>
            {
                new CurvePeak { Index = 300, Centroid = 300, Db = -5, Width = 600 }
            };
            RoiMetrics.Compute(blockedLevels, blockedDistance, 0.0, blockedDistance[599],
                out il, out rl, null, blockedPeaks);
            Check(ref failures, "ROI：窗口无法避开峰时 IL 返回 NaN",
                double.IsNaN(il) && !double.IsNaN(rl));
        }

        // ---------- 峰事件后处理 ----------

        static void RunPeakEventFilter(ref int failures)
        {
            var close = new List<CurvePeak>
            {
                new CurvePeak { Index = 100, Centroid = 100, Db = -10, Width = 1 },
                new CurvePeak { Index = 101, Centroid = 101, Db = -5, Width = 1 }
            };
            List<PeakEvent> merged = PeakEventFilter.Apply(close, 0.001, 0.005, 0.010, 8.0);
            Check(ref failures, "峰事件：<5 mm 合并为一个事件", merged.Count == 1, "实际 " + merged.Count);
            Check(ref failures, "峰事件：合并保留较强者",
                merged.Count == 1 && Math.Abs(merged[0].Peak.Db + 5) < 1e-9
                && merged[0].Status == PeakEventStatus.Merged);

            var sidelobe = new List<CurvePeak>
            {
                new CurvePeak { Index = 100, Centroid = 100, Db = 0, Width = 1 },
                new CurvePeak { Index = 105, Centroid = 105, Db = -20, Width = 1 }
            };
            List<PeakEvent> filtered = PeakEventFilter.Apply(sidelobe, 0.001, 0.005, 0.010, 8.0);
            Check(ref failures, "峰事件：10 mm 内低 8 dB 判旁瓣",
                filtered.Count == 2 && filtered[1].Status == PeakEventStatus.Sidelobe);
        }

        // ---------- config.txt ----------

        static void RunDeviceConfig(ref int failures)
        {
            string path = Path.Combine(Path.GetTempPath(), "gmix_ge_config_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(path,
                "internal_reference_peak_m = 1.5\n" +
                "peak_threshold_db = -80\n" +
                "spatial_average_m = 2\n" +
                "temporal_average_n = 8\n" +
                "roi_start_m = 4.10\n" +
                "roi_end_m = 9.90\n" +
                "display_max_m = 10.50\n");
            try
            {
                DeviceConfig loaded = DeviceConfig.Load(path);
                Check(ref failures, "config：内部参考段", Math.Abs(loaded.InternalReferencePeakM - 1.5) < 1e-12);
                Check(ref failures, "config：峰阈值", Math.Abs(loaded.PeakThresholdDb + 80) < 1e-12);
                Check(ref failures, "config：空间平均/时间平均",
                    loaded.SpatialAverageM == 2 && loaded.TemporalAverageN == 8);
                Check(ref failures, "config：ROI 与显示上限",
                    Math.Abs(loaded.RoiStartM - 4.10) < 1e-12
                    && Math.Abs(loaded.RoiEndM - 9.90) < 1e-12
                    && Math.Abs(loaded.DisplayMaxM - 10.50) < 1e-12);
            }
            finally
            {
                File.Delete(path);
            }

            DeviceConfig missing = DeviceConfig.Load(
                Path.Combine(Path.GetTempPath(), "gmix_ge_missing_" + Guid.NewGuid().ToString("N") + ".txt"));
            Check(ref failures, "config：缺文件回落默认",
                Math.Abs(missing.PeakThresholdDb + 77.5) < 1e-12
                && missing.SpatialAverageM == 1 && missing.TemporalAverageN == 4
                && Math.Abs(missing.DisplayMaxM - 12.00) < 1e-12);
        }

        // ---------- 参考标定 ----------

        static void RunCalibration(ref int failures)
        {
            string path = Path.Combine(Path.GetTempPath(), "gmix_ge_calib_" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path,
                "{\"device\":\"YinXun_2\",\"status\":\"test\"," +
                "\"axis\":{\"a\":0.964511776,\"b_m\":1.089573026}," +
                "\"db\":{\"alpha\":0.9985,\"beta\":94.183066}," +
                "\"level_offset_db\":-90.0," +
                "\"internal_reference_peak_m\":1.089573," +
                "\"lga50_point_count\":82152,\"lga50_pitch_m\":0.000185," +
                "\"mask_before_lga50_m\":0.2,\"vendor_roi_start_m\":3.5}");
            try
            {
                YinXun2ReferenceCalibration loaded = YinXun2ReferenceCalibration.Load(path);
                Check(ref failures, "标定：AxisA", Math.Abs(loaded.AxisA - 0.964511776) < 1e-12);
                Check(ref failures, "标定：显示偏移", Math.Abs(loaded.LevelOffsetDb + 90) < 1e-12);
                Check(ref failures, "标定：轴映射",
                    Math.Abs(loaded.ToYinXunDistance(1.0171) - 2.0708) < 0.001);
            }
            finally
            {
                File.Delete(path);
            }

            string bad = Path.Combine(Path.GetTempPath(), "gmix_ge_bad_" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(bad, "{\"axis\":{\"a\":0.96,\"b_m\":1.0},\"db\":{\"alpha\":0,\"beta\":0}}");
            bool threw = false;
            try { YinXun2ReferenceCalibration.Load(bad); }
            catch (InvalidDataException) { threw = true; }
            finally { File.Delete(bad); }
            Check(ref failures, "标定：DbAlpha=0 拒绝", threw);
        }

        // ---------- 曲线前处理 ----------

        static void RunPreparation(ref int failures)
        {
            var levels = new double[] { -5.0, -4.0, -3.0, -2.0, -1.0, 2.0, 2.0, 7.0, 2.0, 12.0 };
            var distance = new double[levels.Length];
            for (int i = 0; i < distance.Length; i++) distance[i] = 1.00 + i * 0.01;

            YinXun2CurvePreparation.MaskNearEnd(levels, distance, 1.00, 0.05);
            Check(ref failures, "前处理：0~0.05 m 压到中位",
                levels[0] == 2.0 && levels[1] == 2.0 && levels[4] == 2.0);
            Check(ref failures, "前处理：0.05 m 之后不动",
                levels[6] == 2.0 && levels[7] == 7.0 && levels[9] == 12.0);

            var offset = new double[] { -100.0, -90.0, -80.0 };
            YinXun2CurvePreparation.ApplyLevelOffset(offset, -90.0);
            Check(ref failures, "前处理：电平偏移只叠加一次",
                offset[0] == -190.0 && offset[1] == -180.0 && offset[2] == -170.0);
        }

        // ---------- 辅助 ----------

        static bool Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
                return false;
            }
            catch (T)
            {
                return true;
            }
        }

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
    }
}
