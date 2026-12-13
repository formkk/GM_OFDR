using System;
using System.Globalization;
using System.Text;
using Detection.Core;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// C1 契约测试：LGA50 协议常量、白名单、握手、就绪判据、静默门禁、按 ! 定帧与解析。
    /// 全部离线，不依赖真机（真机冒烟另做）。
    /// </summary>
    internal static class OfdrClientTests
    {
        static void Check(ref int failures, string name, bool ok)
        {
            if (!ok)
            {
                failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        static void ExpectError(ref int failures, string name, Action action, ErrorClass expected)
        {
            try
            {
                action();
                failures++;
                Console.WriteLine("FAIL " + name + "（应抛异常但未抛）");
            }
            catch (OfdrException ex)
            {
                if (ex.ErrorClass != expected)
                {
                    failures++;
                    Console.WriteLine("FAIL " + name + "（类别 " + ex.ErrorClass + "，期望 " + expected + "）");
                }
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine("FAIL " + name + "（异常 " + ex.GetType().Name + "：" + ex.Message + "）");
            }
        }

        /// <summary>构造 n 点原始帧：%9.2f + \n，末点 \r，末尾 !。</summary>
        internal static byte[] MakeFrame(params double[] values)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                sb.Append(values[i].ToString("0.00", CultureInfo.InvariantCulture).PadLeft(9));
                sb.Append(i == values.Length - 1 ? '\r' : '\n');
            }
            sb.Append('!');
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        static OfdrClient Build(ScriptedOfdrTransport transport)
        {
            transport.Enqueue(OfdrProtocolConstants.Handshake);
            var client = new OfdrClient(transport, 200, 50, 200);
            client.Connect();
            return client;
        }

        public static void Run(ref int failures)
        {
            RunConstants(ref failures);
            RunHandshake(ref failures);
            RunPointCount(ref failures);
            RunRawDataMode(ref failures);
            RunQuietGate(ref failures);
            RunFrameRead(ref failures);
            RunWhitelist(ref failures);
        }

        static void RunConstants(ref int failures)
        {
            Check(ref failures, "LGA50：帧尾为 '!'",
                OfdrProtocolConstants.FrameTerminator == 0x21);
            Check(ref failures, "LGA50：每点 10 字节",
                OfdrProtocolConstants.BytesPerPoint == 10);
            Check(ref failures, "LGA50：82152 点帧长 = 821521",
                OfdrProtocolConstants.FrameLength(82152) == 821521);
            Check(ref failures, "LGA50：就绪区间 1~999999",
                OfdrProtocolConstants.IsReadyPointCount(82152)
                && !OfdrProtocolConstants.IsReadyPointCount(0)
                && !OfdrProtocolConstants.IsReadyPointCount(1000000));
            Check(ref failures, "LGA50：拒绝负数点数（-2147483648 场景）",
                !OfdrProtocolConstants.IsReadyPointCount(-2147483648));
        }

        static void RunHandshake(ref int failures)
        {
            var transport = new ScriptedOfdrTransport();
            transport.Enqueue(OfdrProtocolConstants.Handshake);
            using (var client = new OfdrClient(transport, 200, 50, 200))
            {
                client.Connect();
                Check(ref failures, "LGA50：建连消费 OSI 握手", client.IsConnected);
            }

            var bad = new ScriptedOfdrTransport();
            bad.Enqueue("ERR");
            using (var client = new OfdrClient(bad, 200, 50, 200))
            {
                ExpectError(ref failures, "LGA50：握手异常判协议错误", client.Connect, ErrorClass.Protocol);
            }

            var down = new ScriptedOfdrTransport();
            down.ThrowOnConnect = true;
            using (var client = new OfdrClient(down, 200, 50, 200))
            {
                ExpectError(ref failures, "LGA50：连接失败判传输错误", client.Connect, ErrorClass.Transport);
            }
        }

        static void RunPointCount(ref int failures)
        {
            var transport = new ScriptedOfdrTransport();
            transport.Replies[OfdrProtocolConstants.CmdLength] = "82152";
            using (var client = Build(transport))
            {
                Check(ref failures, "LGA50：LENGTH 解析 82152", client.QueryPointCount() == 82152);
            }

            var zero = new ScriptedOfdrTransport();
            zero.Replies[OfdrProtocolConstants.CmdLength] = "00000";
            using (var client = Build(zero))
            {
                ExpectError(ref failures, "LGA50：LENGTH 为零判未就绪",
                    () => client.QueryPointCount(), ErrorClass.Device);
            }

            var neg = new ScriptedOfdrTransport();
            neg.Replies[OfdrProtocolConstants.CmdLength] = "-2147";
            using (var client = Build(neg))
            {
                ExpectError(ref failures, "LGA50：LENGTH 负数判未就绪",
                    () => client.QueryPointCount(), ErrorClass.Device);
            }

            var junk = new ScriptedOfdrTransport();
            junk.Replies[OfdrProtocolConstants.CmdLength] = "abcde";
            using (var client = Build(junk))
            {
                ExpectError(ref failures, "LGA50：LENGTH 非数字判协议错误",
                    () => client.QueryPointCount(), ErrorClass.Protocol);
            }

            var silent = new ScriptedOfdrTransport();
            using (var client = Build(silent))
            {
                ExpectError(ref failures, "LGA50：LENGTH 无回执判传输错误",
                    () => client.QueryPointCount(), ErrorClass.Transport);
            }
        }

        static void RunRawDataMode(ref int failures)
        {
            var ok = new ScriptedOfdrTransport();
            ok.Replies[OfdrProtocolConstants.CmdRawDataOn] = OfdrProtocolConstants.ReplySetOk;
            ok.Replies[OfdrProtocolConstants.CmdRawDataOff] = OfdrProtocolConstants.ReplySetOk;
            using (var client = Build(ok))
            {
                client.SetRawData(true);
                client.SetRawData(false);
                Check(ref failures, "LGA50：RAW_DATA_ON/OFF 回 SETOK 通过",
                    ok.Writes.Contains(OfdrProtocolConstants.CmdRawDataOn)
                    && ok.Writes.Contains(OfdrProtocolConstants.CmdRawDataOff));
            }

            var bad = new ScriptedOfdrTransport();
            bad.Replies[OfdrProtocolConstants.CmdRawDataOn] = "ERROR";
            using (var client = Build(bad))
            {
                ExpectError(ref failures, "LGA50：RAW_DATA_ON 非 SETOK 判协议错误",
                    () => client.SetRawData(true), ErrorClass.Protocol);
            }
        }

        static void RunQuietGate(ref int failures)
        {
            var silent = new ScriptedOfdrTransport();
            using (var client = Build(silent))
            {
                client.StopAndAwaitQuiet();
                Check(ref failures, "LGA50：STOP 后静默通过",
                    silent.Writes.Contains(OfdrProtocolConstants.CmdStop));
            }

            // 单帧在途不等于失控：STOP 后应排空到边界再判静默
            var inFlight = new ScriptedOfdrTransport();
            using (var client = Build(inFlight))
            {
                inFlight.Enqueue("   2.170690\n -74.858528\r!");
                client.StopAndAwaitQuiet();
                Check(ref failures, "LGA50：STOP 后单帧在途可排空，不误判失控",
                    inFlight.Writes.Contains(OfdrProtocolConstants.CmdStop));
            }

            // 持续推流（排空后仍有数据）才判不可控
            var endless = new ScriptedOfdrTransport { EndlessStream = true };
            using (var client = Build(endless))
            {
                ExpectError(ref failures, "LGA50：持续推流判设备不可控（TBD-D13）",
                    () => client.StopAndAwaitQuiet(50), ErrorClass.Device);
            }
        }

        static void RunFrameRead(ref int failures)
        {
            var frame = MakeFrame(-52.81, -53.02, -52.77, -100.5, -101.2);

            var transport = new ScriptedOfdrTransport();
            using (var client = Build(transport))
            {
                transport.Enqueue(frame);
                client.StartScan();
                byte[] raw = client.ReadRawFrame(5);
                Check(ref failures, "LGA50：按 ! 定帧取到完整帧",
                    raw.Length == OfdrProtocolConstants.FrameLength(5)
                    && raw[raw.Length - 1] == OfdrProtocolConstants.FrameTerminator);

                int failuresInParse;
                double[] values = OfdrClient.ParseRawPoints(raw, 5, out failuresInParse);
                Check(ref failures, "LGA50：解析无失败且值正确",
                    failuresInParse == 0
                    && Math.Abs(values[0] + 52.81) < 1e-9
                    && Math.Abs(values[3] + 100.5) < 1e-9);
            }

            // 帧长短于点数×10+1 → invalidFrame（测量类）
            var shortFrame = new ScriptedOfdrTransport();
            using (var client = Build(shortFrame))
            {
                shortFrame.Enqueue(MakeFrame(-60.0, -61.0, -62.0, -63.0));
                ExpectError(ref failures, "LGA50：帧长不符判 invalidFrame",
                    () => client.ReadRawFrame(5), ErrorClass.Measurement);
            }

            // 帧未收齐 → 传输超时
            var truncated = new ScriptedOfdrTransport();
            using (var client = Build(truncated))
            {
                truncated.Enqueue(MakeFrame(-60.0, -61.0, -62.0, -63.0, -64.0).SubArray(0, 40));
                ExpectError(ref failures, "LGA50：帧未收齐判传输超时",
                    () => client.ReadRawFrame(5), ErrorClass.Transport);
            }

            int parseFailures;
            OfdrClient.ParseRawPoints(MakeFrame(1.0, 2.0), 2, out parseFailures);
            Check(ref failures, "LGA50：合法帧解析零失败", parseFailures == 0);

            byte[] corrupt = Encoding.ASCII.GetBytes("  abc.def\n        1\r!");
            int corruptFailures;
            OfdrClient.ParseRawPoints(corrupt, 2, out corruptFailures);
            Check(ref failures, "LGA50：损坏点计数计入 failures", corruptFailures == 1);
        }

        static void RunWhitelist(ref int failures)
        {
            var transport = new ScriptedOfdrTransport();
            using (var client = Build(transport))
            {
                ExpectError(ref failures, "LGA50：拒绝 LENGTH_41076（会触发自主扫描）",
                    () => client.Send("LENGTH_41076"), ErrorClass.Configuration);
                ExpectError(ref failures, "LGA50：拒绝 START 带参数",
                    () => client.Send("START_1"), ErrorClass.Configuration);

                client.Send("FIBER_START_0.100");
                Check(ref failures, "LGA50：接受 FIBER_START_x.xxx",
                    transport.Writes.Contains("FIBER_START_0.100"));
                Check(ref failures, "LGA50：被拒指令未下发",
                    !transport.Writes.Contains("LENGTH_41076"));
            }
        }
    }

    internal static class ArrayTools
    {
        public static byte[] SubArray(this byte[] source, int offset, int count)
        {
            var result = new byte[count];
            Array.Copy(source, offset, result, 0, count);
            return result;
        }
    }
}
