using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>暴露 Exchange 的测试客户端，用于逐条回放夹具中的原始命令体。</summary>
    internal sealed class RawClient : OcsClientBase
    {
        public RawClient(IOcsTransport transport, int timeoutMs) : base(transport, timeoutMs) { }

        public string SendBody(string body)
        {
            return Exchange(body, DefaultTimeoutMs);
        }
    }

    internal static class Program
    {
        const int Timeout = 300;

        static int Main(string[] args)
        {
            // 真机冒烟：dotnet run --project ... -- --live-ofdr [host] [port]
            if (args.Length > 0 && args[0] == "--live-ofdr")
            {
                string host = args.Length > 1 ? args[1] : "192.168.2.26";
                int port = args.Length > 2 ? int.Parse(args[2]) : 4300;
                double markA = args.Length > 3 ? double.Parse(args[3]) : 0;
                double markD = args.Length > 4 ? double.Parse(args[4]) : 0;
                try
                {
                    return OfdrLiveSmoke.Run(host, port, markA, markD);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("LIVE FATAL: " + ex);
                    return 2;
                }
            }

            // 真机批量联调：--live-table [host] [inFrom] [inTo] [outFrom] [outTo] [samples]
            if (args.Length > 0 && args[0] == "--live-table")
            {
                string liveHost = args.Length > 1 ? args[1] : "192.168.2.26";
                int inFrom = args.Length > 2 ? int.Parse(args[2]) : 1;
                int inTo = args.Length > 3 ? int.Parse(args[3]) : 8;
                int outFrom = args.Length > 4 ? int.Parse(args[4]) : 1;
                int outTo = args.Length > 5 ? int.Parse(args[5]) : 8;
                int samples = args.Length > 6 ? int.Parse(args[6]) : 1;
                try
                {
                    return LiveTable.Run(liveHost, inFrom, inTo, outFrom, outTo, samples);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("LIVE TABLE FATAL: " + ex);
                    return 2;
                }
            }

            // 1×8 单级拓扑（OFDR → 1×8 → 8 跳线 → 模块）：--live-1x8-module [host] [com1x8] [chFrom] [chTo] [frames] [settleMs] [outDir]
            if (args.Length > 0 && args[0] == "--live-1x8-module")
            {
                string modHost = args.Length > 1 && args[1].Length > 0 ? args[1] : "192.168.2.26";
                string modCom = args.Length > 2 && args[2].Length > 0 ? args[2] : "COM4";
                int modFrom = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1;
                int modTo = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 8;
                int modFrames = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 3;
                int modSettle = args.Length > 6 ? int.Parse(args[6], CultureInfo.InvariantCulture) : 1000;
                string modDir = args.Length > 7 && args[7].Length > 0
                    ? args[7]
                    : System.IO.Path.Combine(".tmp", "module-1x8",
                        DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                try
                {
                    return Live1x8Module.Run(modHost, modCom, modFrom, modTo, modFrames, modSettle, modDir);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("MODULE 1X8 FATAL: " + ex);
                    return 2;
                }
            }

            // 指纹采集：--live-capture [host] [frames] [outDir] [settleMs] [inChannel] [outChannel]
            if (args.Length > 0 && args[0] == "--live-capture")
            {
                string capHost = args.Length > 1 ? args[1] : "192.168.2.26";
                int capFrames = args.Length > 2 ? int.Parse(args[2]) : 16;
                string capDir = args.Length > 3 ? args[3] : "CNN/data/ocs8x8";
                int capSettle = args.Length > 4 ? int.Parse(args[4]) : 200;
                int capIn = args.Length > 5 ? int.Parse(args[5]) : 0;
                int capOut = args.Length > 6 ? int.Parse(args[6]) : 0;
                try
                {
                    return LiveCapture.Run(capHost, capFrames, capDir, capSettle, capIn, capOut);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("CAPTURE FATAL: " + ex);
                    return 2;
                }
            }

            // 全量原始帧采集（8 输入 × 8 输出）：--live-capture-all [host] [frames] [outDir] [inChannel]
            //   inChannel 省略或 0 = 轮询全部 8 个输入；1~8 = 只采该输入（用于单路补采）
            if (args.Length > 0 && args[0] == "--live-capture-all")
            {
                string allHost = args.Length > 1 ? args[1] : "192.168.2.26";
                int allFrames = args.Length > 2 ? int.Parse(args[2]) : 2;
                string allDir = args.Length > 3
                    ? args[3]
                    : System.IO.Path.Combine("CNN", "data", "rawdata",
                        "capture_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                int allIn = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 0;
                try
                {
                    var cfg = new JumperFingerprintConfig();
                    bool poll = allIn < 1 || allIn > 8;
                    if (!poll) cfg.InputChannel = allIn;
                    using (var runner = Orchestration.JumperMaintenanceRunner.Create(allHost, "COM4", "COM3"))
                    {
                        Orchestration.JumperRawCaptureResult result = runner.CaptureRaw(
                            cfg, allFrames, allDir, poll,
                            (port, text) => Console.WriteLine("IN/OUT" + port + " " + text),
                            System.Threading.CancellationToken.None);
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                            "SAVED {0} frames / {1} routes -> {2}",
                            result.SavedFrames, result.RouteCount, result.OutDir));
                        return result.SavedFrames > 0 ? 0 : 1;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("CAPTURE ALL FATAL: " + ex);
                    return 2;
                }
            }

            // 临时标定：--live-calibrate [host]
            if (args.Length > 0 && args[0] == "--live-calibrate")
            {
                string calHost = args.Length > 1 ? args[1] : "192.168.2.26";
                try { return LiveCalibrate.Run(calHost); }
                catch (Exception ex) { Console.WriteLine("CALIBRATE FATAL: " + ex); return 2; }
            }

            // 映讯_2 真机冒烟：--live-yinxun2 [sdkDir] [m] [n] [roiStart] [roiEnd] [timeoutMs]
            if (args.Length > 0 && args[0] == "--live-yinxun2")
            {
                try
                {
                    string yx2Sdk = args.Length > 1 && args[1].Length > 0 ? args[1] : null;
                    uint yx2M = args.Length > 2
                        ? uint.Parse(args[2], CultureInfo.InvariantCulture)
                        : YinXun2ProtocolConstants.DefaultSpatialAverageM;
                    uint yx2N = args.Length > 3
                        ? uint.Parse(args[3], CultureInfo.InvariantCulture)
                        : YinXun2ProtocolConstants.DefaultTemporalAverageN;
                    double yx2RoiStart = args.Length > 4
                        ? double.Parse(args[4], CultureInfo.InvariantCulture)
                        : 3.5;
                    double yx2RoiEnd = args.Length > 5
                        ? double.Parse(args[5], CultureInfo.InvariantCulture)
                        : 20.0;
                    int yx2Timeout = args.Length > 6 ? int.Parse(args[6], CultureInfo.InvariantCulture) : 30000;
                    return YinXun2LiveSmoke.Run(yx2Sdk, yx2M, yx2N, yx2RoiStart, yx2RoiEnd, yx2Timeout);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("LIVE YX2 FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 映讯_2 真机指标表：--live-yinxun2-table [inFrom] [inTo] [outFrom] [outTo] [samples]
            if (args.Length > 0 && args[0] == "--live-yinxun2-table")
            {
                try
                {
                    int yx2InFrom = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 1;
                    int yx2InTo = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
                    int yx2OutFrom = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1;
                    int yx2OutTo = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 2;
                    int yx2Samples = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 1;
                    double yx2Margin = args.Length > 6
                        ? double.Parse(args[6], CultureInfo.InvariantCulture)
                        : 0.0;
                    uint yx2TemporalN = args.Length > 7
                        ? uint.Parse(args[7], CultureInfo.InvariantCulture)
                        : YinXun2ProtocolConstants.DefaultTemporalAverageN;
                    return YinXun2LiveTable.Run(yx2InFrom, yx2InTo, yx2OutFrom, yx2OutTo, yx2Samples,
                        yx2Margin, yx2TemporalN);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("LIVE YX2 TABLE FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 离线复算昊衡 64 路：--offline-lga50-table [captureDir]
            if (args.Length > 0 && args[0] == "--offline-lga50-table")
            {
                try
                {
                    string captureDir = args.Length > 1 ? args[1] : null;
                    return OfflineLga50Table.Run(captureDir);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("LGA50 OFFLINE FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 映讯_2 全量原始数据：--live-yinxun2-capture [frames] [outDir]
            if (args.Length > 0 && args[0] == "--live-yinxun2-capture")
            {
                try
                {
                    int capFrames = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 4;
                    string capOut = args.Length > 2 ? args[2] : null;
                    return YinXun2FullCapture.Run(capFrames, capOut);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("YX2 CAPTURE FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 映讯_2 长时间稳定性：--stability-yinxun2 [hours] [framesPerPath] [outDir] [com1x8] [com8x8]
            //   [m] [n] [roiStartM] [roiEndM] [maxRounds] [minFreeGb]
            if (args.Length > 0 && args[0] == "--stability-yinxun2")
            {
                try
                {
                    double runHours = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 15.0;
                    int runFrames = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 8;
                    string runOut = args.Length > 3 && args[3].Length > 0 ? args[3] : null;
                    string runCom1 = args.Length > 4 && args[4].Length > 0 ? args[4] : "COM4";
                    string runCom8 = args.Length > 5 && args[5].Length > 0 ? args[5] : "COM3";
                    uint runM = args.Length > 6
                        ? uint.Parse(args[6], CultureInfo.InvariantCulture)
                        : YinXun2ProtocolConstants.DefaultSpatialAverageM;
                    uint runN = args.Length > 7
                        ? uint.Parse(args[7], CultureInfo.InvariantCulture)
                        : YinXun2ProtocolConstants.DefaultTemporalAverageN;
                    double runRoiStart = args.Length > 8 ? double.Parse(args[8], CultureInfo.InvariantCulture) : -1;
                    double runRoiEnd = args.Length > 9 ? double.Parse(args[9], CultureInfo.InvariantCulture) : -1;
                    int runMaxRounds = args.Length > 10 ? int.Parse(args[10], CultureInfo.InvariantCulture) : 0;
                    double runMinFreeGb = args.Length > 11 ? double.Parse(args[11], CultureInfo.InvariantCulture) : 150;
                    return YinXun2Stability.Run(runHours, runFrames, runOut, runCom1, runCom8,
                        runM, runN, runRoiStart, runRoiEnd, runMaxRounds, runMinFreeGb);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("STABILITY FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 两次映讯_2 会话稳定性对比：--compare-yinxun2-sessions [dirA] [dirB] [framesPerPath]
            if (args.Length > 0 && args[0] == "--compare-yinxun2-sessions")
            {
                try
                {
                    string sessionA = args.Length > 1 && args[1].Length > 0 ? args[1] : null;
                    string sessionB = args.Length > 2 && args[2].Length > 0 ? args[2] : null;
                    int compareFrames = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 8;
                    return YinXun2SessionCompare.Run(sessionA, sessionB, compareFrames);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("COMPARE SESSIONS FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 双机离线对比：--compare-ofdr [yxDir] [lgaDir] [frames]
            if (args.Length > 0 && args[0] == "--compare-ofdr")
            {
                try
                {
                    string yxDir = args.Length > 1 ? args[1] : null;
                    string lgaDir = args.Length > 2 ? args[2] : null;
                    int cmpFrames = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 4;
                    return OfdrDeviceCompare.Run(yxDir, lgaDir, cmpFrames);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("COMPARE FATAL: " + ex.Message);
                    return 2;
                }
            }

            // 帧间漂移对比：--compare-drift [yxDir] [lgaDir] [in] [out] [frames]
            if (args.Length > 0 && args[0] == "--compare-drift")
            {
                try
                {
                    string dYx = args.Length > 1 && args[1].Length > 0 ? args[1] : null;
                    string dLga = args.Length > 2 && args[2].Length > 0 ? args[2] : null;
                    int dIn = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1;
                    int dOut = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 1;
                    int dFrames = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 4;
                    return OfdrDriftCompare.Run(dYx, dLga, dIn, dOut, dFrames);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("DRIFT FATAL: " + ex.Message);
                    return 2;
                }
            }

            int failures = 0;
            try
            {
                RunConstants(ref failures);
                RunStateModel(ref failures);
                RunParser(ref failures);
                RunFixtureReplay(ref failures);
                RunClients(ref failures);
                RunErrorMapping(ref failures);
                RunLocalRejection(ref failures);
                RunCompleteFrame(ref failures);
                RunSerialization(ref failures);
                RunFrameLog(ref failures);
                OfdrClientTests.Run(ref failures);
                CurveMappingTests.Run(ref failures);
                DemoParityTests.Run(ref failures);
                YinXun2CalibrationTests.Run(ref failures);
                YinXun2ClientTests.Run(ref failures);
                YinXun2TableTests.Run(ref failures);
                PufValidationTests.Run(ref failures);
                JumperFingerprintTests.Run(ref failures);
                OrchestrationTests.Run(ref failures);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL: " + ex);
                return 2;
            }

            Console.WriteLine(failures == 0 ? "PASS detection vendor+orchestration" : "FAIL detection: " + failures);
            return failures == 0 ? 0 : 1;
        }

        // ---------- 常量 ----------

        static void RunConstants(ref int failures)
        {
            Check(ref failures, "常量：1×8 波特率 9600", OcsProtocolConstants.BaudRate1x8 == 9600);
            Check(ref failures, "常量：8×8 波特率 115200（厂商文档 9600 与实物不符）",
                OcsProtocolConstants.BaudRate8x8 == 115200);
            Check(ref failures, "常量：帧定界符 < >",
                OcsProtocolConstants.FrameStart == '<' && OcsProtocolConstants.FrameEnd == '>');
            Check(ref failures, "常量：错误响应字面量",
                OcsProtocolConstants.ResponseError == "<ERROR>"
                && OcsProtocolConstants.ResponseErrorSetValue == "<ER_SetValue>");
            Check(ref failures, "常量：通道取值域 0..8",
                OcsProtocolConstants.MinChannel == 0 && OcsProtocolConstants.MaxChannel == 8);
        }

        // ---------- 状态模型 ----------

        static void RunStateModel(ref int failures)
        {
            Check(ref failures, "Ocs1x8State 越界拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { new Ocs1x8State(9); }));

            Check(ref failures, "Ocs8x8State 长度必须为 8",
                Throws<ArgumentException>(delegate { new Ocs8x8State(new int[7]); }));

            Ocs8x8State identity = Ocs8x8State.Identity();
            Check(ref failures, "Ocs8x8State 单位矩阵 IN3→OUT3", identity.OutputOf(3) == 3);
            Check(ref failures, "Ocs8x8State 占用检测 IN2 占用 OUT2", identity.FindOccupant(2, 1) == 2);
            Check(ref failures, "Ocs8x8State 断开后不占用", identity.With(2, 0).FindOccupant(2, 1) == 0);
            Check(ref failures, "Ocs8x8State With 不修改原状态", identity.OutputOf(2) == 2);
            Check(ref failures, "Ocs1x8State 断开语义", new Ocs1x8State(0).IsDisconnected);
        }

        // ---------- 解析器 ----------

        static void RunParser(ref int failures)
        {
            Check(ref failures, "Payload 去定界符", OcsResponseParser.Payload("<ABC>") == "ABC");
            Check(ref failures, "Payload 缺定界符返回 null", OcsResponseParser.Payload("ABC") == null);

            int input;
            int output;
            Check(ref failures, "解析设置回包 <1-03>",
                OcsResponseParser.TryParseSetAck("<1-03>", out input, out output) && input == 1 && output == 3);
            Check(ref failures, "解析单路状态 <SW4-02>",
                OcsResponseParser.TryParseSwitchState("<SW4-02>", out input, out output) && input == 4 && output == 2);

            int[] matrix;
            Check(ref failures, "解析全量矩阵 <SW01_..._08>",
                OcsResponseParser.TryParseMatrix("<SW01_02_03_04_05_06_07_08>", out matrix)
                && matrix.Length == 8 && matrix[0] == 1 && matrix[7] == 8);
            Check(ref failures, "解析全量矩阵含断开 <SW00_01_...>",
                OcsResponseParser.TryParseMatrix("<SW00_01_03_04_05_06_07_08>", out matrix)
                && matrix[0] == 0 && matrix[1] == 1);
            Check(ref failures, "解析全量矩阵分段数不足时失败",
                !OcsResponseParser.TryParseMatrix("<SW01_02>", out matrix));
            Check(ref failures, "解析全量矩阵含越界值时失败",
                !OcsResponseParser.TryParseMatrix("<SW01_02_03_04_05_06_07_09>", out matrix));

            Check(ref failures, "构造单路命令 SETSW1-03",
                OcsResponseParser.BuildRouteCommand(1, 3) == "SETSW1-03");
            Check(ref failures, "构造断开命令 SETSW8-00",
                OcsResponseParser.BuildRouteCommand(8, 0) == "SETSW8-00");
            Check(ref failures, "构造整矩阵命令 SETSW12345678",
                OcsResponseParser.BuildMatrixCommand(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }) == "SETSW12345678");
        }

        // ---------- 夹具回放（实机抓包） ----------

        static void RunFixtureReplay(ref int failures)
        {
            string path = FrameFixture.ResolvePath();
            if (path == null)
            {
                Check(ref failures, "夹具 tests/fixtures/ocs/protocol_frames.txt 存在", false, "未找到夹具");
                return;
            }

            List<FrameSample> samples = FrameFixture.Load(path);
            Check(ref failures, "夹具至少包含 20 条记录", samples.Count >= 20, "实际 " + samples.Count);

            int replayed = 0;
            foreach (FrameSample sample in samples)
            {
                // 半帧挂起属真实串口缓冲行为，Mock 无法模拟；由 RunCompleteFrame 从发送侧保证不发半帧。
                if (sample.Label.StartsWith("missing_close", StringComparison.Ordinal)) continue;

                string body = FrameFixture.ToCommandBody(sample.Request);
                var mock = new MemoryOcsTransport();
                mock.Open();
                var client = new RawClient(mock, Timeout);

                if (string.IsNullOrEmpty(body))
                {
                    bool rejected = Throws<ArgumentException>(delegate { client.SendBody(body ?? string.Empty); });
                    Check(ref failures, "夹具 " + sample.Label + "：空命令本地拒绝", rejected);
                    Check(ref failures, "夹具 " + sample.Label + "：空命令未发送", mock.Written.Count == 0);
                    replayed++;
                    continue;
                }

                if (!sample.ExpectTimeout) mock.Map(sample.Request, sample.Response);
                else mock.SimulateReadTimeout = true;

                bool deviceError = IsDeviceError(sample.Response);
                try
                {
                    string actual = client.SendBody(body);
                    bool ok = !sample.ExpectTimeout && !deviceError && actual == sample.Response;
                    Check(ref failures, "夹具 " + sample.Label + "：" + body, ok,
                        ok ? null : "实际回包 " + actual);
                }
                catch (OcsTransportException)
                {
                    Check(ref failures, "夹具 " + sample.Label + "：预期超时", sample.ExpectTimeout);
                }
                catch (OcsDeviceException ex)
                {
                    Check(ref failures, "夹具 " + sample.Label + "：设备错误映射",
                        deviceError && ex.Class == ErrorClass.Device, ex.Message);
                }
                catch (OcsProtocolException ex)
                {
                    Check(ref failures, "夹具 " + sample.Label + "：不应判为协议错误", false, ex.Message);
                }
                replayed++;
            }

            Check(ref failures, "夹具回放覆盖条数", replayed >= 20, "回放 " + replayed);
        }

        // ---------- 客户端命令 ----------

        static void RunClients(ref int failures)
        {
            // 1×8
            var m1 = new MemoryOcsTransport();
            m1.Open();
            m1.Map("<IDN?>", "<GK,GK-OSW-1X8-SM-1315-FU-R-01,2026-08-16,VERSION1.0>")
              .Map("<SN?>", "<26081501>")
              .Map("<QURSW?>", "<SW1-03>")
              .Map("<SETSW1-03>", "<1-03>");

            var c1 = new Ocs1x8Client(m1, Timeout);
            OcsDeviceInfo info1 = c1.Identify();
            Check(ref failures, "1×8 型号识别", info1.ModelMatches(OcsProtocolConstants.ModelToken1x8), info1.Model);
            Check(ref failures, "1×8 不误认 8×8", !info1.ModelMatches(OcsProtocolConstants.ModelToken8x8));
            Check(ref failures, "1×8 SN 查询", c1.ReadSerialNumber() == "26081501");
            Check(ref failures, "1×8 状态查询", c1.QueryState().Output == 3);
            Check(ref failures, "1×8 设置通道", c1.SetOutput(3).Output == 3);

            // 1×8 返回非预期输入通道
            var m1bad = new MemoryOcsTransport();
            m1bad.Open();
            m1bad.Map("<QURSW?>", "<SW2-03>");
            var c1bad = new Ocs1x8Client(m1bad, Timeout);
            Check(ref failures, "1×8 拒绝非预期输入通道",
                Throws<OcsProtocolException>(delegate { c1bad.QueryState(); }));

            // 8×8
            var m8 = new MemoryOcsTransport();
            m8.Open();
            m8.Map("<IDN?>", "<GK,GK-OSW-8x8-SM-1315-FU-R-01,2026-08-15,VERSION1.0>")
              .Map("<SN?>", "<26081502>")
              .Map("<QURSW?>", "<SW01_02_03_04_05_06_07_08>")
              .Map("<QURSW4?>", "<SW4-02>")
              .Map("<SETSW8-00>", "<8-00>");

            var c8 = new Ocs8x8Client(m8, Timeout);
            OcsDeviceInfo info8 = c8.Identify();
            Check(ref failures, "8×8 型号识别", info8.ModelMatches(OcsProtocolConstants.ModelToken8x8), info8.Model);

            Ocs8x8State all = c8.QueryAll();
            Check(ref failures, "8×8 全量查询", all.OutputOf(1) == 1 && all.OutputOf(8) == 8);
            Check(ref failures, "8×8 单路查询", c8.QueryOutput(4) == 2);
            Check(ref failures, "8×8 单路断开", c8.SetRoute(8, 0).OutputOf(8) == 0);

            // 整矩阵设置
            var m8m = new MemoryOcsTransport();
            m8m.Open();
            m8m.Map("<SETSW87654321>", "<OK>");
            var c8m = new Ocs8x8Client(m8m, Timeout);
            Ocs8x8State reversed = c8m.SetMatrix(new[] { 8, 7, 6, 5, 4, 3, 2, 1 });
            Check(ref failures, "8×8 整矩阵设置", reversed.OutputOf(1) == 8 && reversed.OutputOf(8) == 1);

            // 复位后状态失效
            var m8r = new MemoryOcsTransport();
            m8r.Open();
            m8r.Map("<QURSW?>", "<SW01_02_03_04_05_06_07_08>")
               .Map("<RST>", "<OK>");
            var c8r = new Ocs8x8Client(m8r, Timeout);
            c8r.QueryAll();
            c8r.Reset(Timeout);
            Check(ref failures, "8×8 复位后矩阵缓存失效", c8r.KnownMatrix == null);
        }

        // ---------- 错误映射 ----------

        static void RunErrorMapping(ref int failures)
        {
            CheckMapsTo(ref failures, "<ERROR>", "设备错误 <ERROR>", ErrorClass.Device, true);
            CheckMapsTo(ref failures, "<ER_SetValue>", "设备错误 <ER_SetValue>", ErrorClass.Device, true);
            CheckMapsTo(ref failures, "ABC", "协议错误：不以 < 起始", ErrorClass.Protocol, false);
            CheckMapsTo(ref failures, "<ABC", "协议错误：不以 > 结束", ErrorClass.Protocol, false);
            CheckMapsTo(ref failures, "<AB?C>", "协议错误：回包含问号", ErrorClass.Protocol, false);
            CheckMapsTo(ref failures, "<" + new string('A', 300) + ">", "协议错误：回包超长", ErrorClass.Protocol, false);
        }

        static void CheckMapsTo(ref int failures, string response, string label, ErrorClass expected, bool device)
        {
            var mock = new MemoryOcsTransport();
            mock.Open();
            mock.Map("<ABC>", response);
            var client = new RawClient(mock, Timeout);
            try
            {
                client.SendBody("ABC");
                Check(ref failures, label, false, "未抛出异常");
            }
            catch (OcsException ex)
            {
                Check(ref failures, label, ex.Class == expected, "实际类别 " + ex.Class);
                if (device)
                    Check(ref failures, label + "：携带原始回包", ex.RawResponse == response);
            }
        }

        // ---------- 本地拒绝（发送前） ----------

        static void RunLocalRejection(ref int failures)
        {
            var mock = new MemoryOcsTransport();
            mock.Open();
            mock.Map("<QURSW?>", "<SW01_02_03_04_05_06_07_08>");
            var c8 = new Ocs8x8Client(mock, Timeout);

            bool conflict = Throws<OcsRouteConflictException>(delegate { c8.SetRoute(1, 2); });
            Check(ref failures, "8×8 单路唯一性本地拒绝", conflict);
            Check(ref failures, "冲突时仅发送了查询帧", mock.Written.Count == 1, "实际 " + mock.Written.Count);

            OcsRouteConflictException captured = null;
            try { c8.SetRoute(1, 2); }
            catch (OcsRouteConflictException ex) { captured = ex; }
            Check(ref failures, "冲突归类为 Configuration",
                captured != null && captured.Class == ErrorClass.Configuration);

            bool matrixConflict = Throws<OcsRouteConflictException>(
                delegate { c8.SetMatrix(new[] { 1, 1, 3, 4, 5, 6, 7, 8 }, Timeout); });
            Check(ref failures, "8×8 整矩阵重复输出本地拒绝", matrixConflict);
            Check(ref failures, "整矩阵冲突未发送", mock.Written.Count == 1, "实际 " + mock.Written.Count);

            Check(ref failures, "8×8 输入越界拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { c8.SetRoute(0, 1); }));
            Check(ref failures, "8×8 输出越界拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { c8.SetRoute(1, 9); }));
            Check(ref failures, "8×8 整矩阵长度错误拒绝",
                Throws<ArgumentException>(delegate { c8.SetMatrix(new[] { 1, 2, 3 }, Timeout); }));

            var c1 = new Ocs1x8Client(new MemoryOcsTransport(), Timeout);
            Check(ref failures, "1×8 输出越界拒绝",
                Throws<ArgumentOutOfRangeException>(delegate { c1.SetOutput(9); }));
        }

        // ---------- 完整帧 ----------

        static void RunCompleteFrame(ref int failures)
        {
            var mock = new MemoryOcsTransport();
            mock.Open();
            mock.Map("<IDN?>", "<GK,GK-OSW-1X8-SM-1315-FU-R-01,2026-08-16,VERSION1.0>");
            var c1 = new Ocs1x8Client(mock, Timeout);
            c1.Identify();

            bool ok = mock.Written.Count == 1;
            string detail = null;
            foreach (string frame in mock.Written)
            {
                if (frame.Length < 2 || frame[0] != '<' || frame[frame.Length - 1] != '>')
                {
                    ok = false;
                    detail = "未完整定界：" + frame;
                    break;
                }
                if (frame.IndexOf('\r') >= 0 || frame.IndexOf('\n') >= 0)
                {
                    ok = false;
                    detail = "含结束符：" + OcsException.ToHexDigest(frame);
                    break;
                }
            }
            Check(ref failures, "发送帧总是完整 <...> 且不带结束符", ok, detail);

            var c = new RawClient(mock, Timeout);
            Check(ref failures, "命令体含定界符时本地拒绝",
                Throws<ArgumentException>(delegate { c.SendBody("<IDN?>"); }));
        }

        // ---------- 串行化 ----------

        static void RunSerialization(ref int failures)
        {
            var mock = new MemoryOcsTransport();
            mock.Open();
            mock.Map("<SN?>", "<26081501>");
            var client = new RawClient(mock, Timeout);

            const int workers = 8;
            const int perWorker = 10;
            var tasks = new Task[workers];
            for (int i = 0; i < workers; i++)
            {
                tasks[i] = Task.Run(delegate
                {
                    for (int k = 0; k < perWorker; k++) client.SendBody("SN?");
                });
            }
            Task.WaitAll(tasks);

            Check(ref failures, "并发调用全部完成",
                mock.Written.Count == workers * perWorker, "实际 " + mock.Written.Count);

            bool allComplete = true;
            foreach (string frame in mock.Written)
            {
                if (frame != "<SN?>") { allComplete = false; break; }
            }
            Check(ref failures, "并发下每条帧均完整且唯一对应一次调用", allComplete);
        }

        // ---------- 帧日志 ----------

        static void RunFrameLog(ref int failures)
        {
            var mock = new MemoryOcsTransport();
            mock.Open();
            mock.Map("<SN?>", "<26081501>");
            var client = new Ocs1x8Client(mock, 500);

            OcsFrameLog captured = null;
            client.FrameExchanged += delegate(OcsFrameLog log) { captured = log; };
            client.ReadSerialNumber();

            Check(ref failures, "FrameExchanged 触发", captured != null);
            if (captured == null) return;

            Check(ref failures, "日志含请求原文", captured.Request == "<SN?>", captured.Request);
            Check(ref failures, "日志含回包原文", captured.Response == "<26081501>", captured.Response);
            Check(ref failures, "日志标记成功", captured.Succeeded);
            Check(ref failures, "日志含耗时", captured.ElapsedMs >= 0);

            var mock2 = new MemoryOcsTransport();
            mock2.Open();
            mock2.Map("<SN?>", "<ERROR>");
            var client2 = new Ocs1x8Client(mock2, 500);
            OcsFrameLog failureLog = null;
            client2.FrameExchanged += delegate(OcsFrameLog log) { failureLog = log; };
            try { client2.ReadSerialNumber(); }
            catch (OcsDeviceException) { }

            Check(ref failures, "失败也写入帧日志", failureLog != null && !failureLog.Succeeded);
            Check(ref failures, "失败日志带错误分类",
                failureLog != null && failureLog.ErrorClass == ErrorClass.Device);
        }

        // ---------- 辅助 ----------

        static bool IsDeviceError(string response)
        {
            return string.Equals(response, OcsProtocolConstants.ResponseError, StringComparison.Ordinal)
                || string.Equals(response, OcsProtocolConstants.ResponseErrorSetValue, StringComparison.Ordinal);
        }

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
