using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Detection.Core;

namespace Detection.Vendor
{
    /// <summary>
    /// LGA50-D 远程协议客户端：只做协议动作，不做指标计算与文件 IO（规则 30）。
    /// 实现依据 SDD §8.1.1 六条硬约束：
    /// 一批一次 RAW 模式、每路径独立取帧、STOP 静默门禁、指令白名单、LENGTH 就绪判据、按 <c>!</c> 定帧。
    /// </summary>
    public sealed class OfdrClient : IDisposable
    {
        readonly IOfdrTransport _transport;
        readonly int _commandTimeoutMs;
        readonly int _quietWindowMs;
        readonly int _rawFrameTimeoutMs;
        byte[] _scratch = new byte[262144];

        /// <param name="commandTimeoutMs">单条指令回执超时（实测量级 1~6 ms，取 1000 ms 留余量）。</param>
        /// <param name="quietWindowMs">静默判定窗口：窗口内无任何字节才算静默。</param>
        /// <param name="rawFrameTimeoutMs">收满一帧原始曲线的超时（821 KB，实测 450~801 ms）。</param>
        public OfdrClient(IOfdrTransport transport, int commandTimeoutMs = 1000,
            int quietWindowMs = 120, int rawFrameTimeoutMs = 5000)
        {
            if (transport == null) throw new ArgumentNullException("transport");
            if (commandTimeoutMs <= 0) throw new ArgumentOutOfRangeException("commandTimeoutMs");
            if (quietWindowMs <= 0) throw new ArgumentOutOfRangeException("quietWindowMs");
            if (rawFrameTimeoutMs <= 0) throw new ArgumentOutOfRangeException("rawFrameTimeoutMs");

            _transport = transport;
            _commandTimeoutMs = commandTimeoutMs;
            _quietWindowMs = quietWindowMs;
            _rawFrameTimeoutMs = rawFrameTimeoutMs;
        }

        public bool IsConnected
        {
            get { return _transport.IsConnected; }
        }

        // ---------- 会话 ----------

        /// <summary>建连并消费设备主动下发的 <c>OSI</c> 握手（3 字节、无结束符）。</summary>
        public void Connect()
        {
            _transport.Connect();

            byte[] buffer = new byte[OfdrProtocolConstants.Handshake.Length];
            int got = 0;
            long deadline = Now() + _commandTimeoutMs;
            while (got < buffer.Length && Now() < deadline)
            {
                int n = _transport.Read(buffer, got, buffer.Length - got, _commandTimeoutMs);
                if (n > 0) got += n;
            }

            string handshake = Encoding.ASCII.GetString(buffer, 0, got);
            if (handshake != OfdrProtocolConstants.Handshake)
            {
                throw new OfdrException(ErrorClass.Protocol,
                    "未收到 OSI 握手（收到 \"" + handshake + "\"），设备远程控制可能未开启");
            }
        }

        public void Close()
        {
            _transport.Close();
        }

        // ---------- 指令 ----------

        /// <summary>发送白名单内的指令；不在白名单一律拒绝（TBD-D13：禁止 <c>LENGTH_x</c> 之类试探）。</summary>
        public void Send(string command)
        {
            if (!OfdrProtocolConstants.IsAllowedCommand(command))
            {
                throw new OfdrException(ErrorClass.Configuration,
                    "指令不在白名单：" + (command ?? "(null)"));
            }
            _transport.Write(command);
        }

        /// <summary>发送 <c>STOP</c>。设备无回执，是否真的停下必须由 <see cref="AwaitQuiet"/> 验证。</summary>
        public void Stop()
        {
            Send(OfdrProtocolConstants.CmdStop);
        }

        /// <summary>发送 <c>START</c>。无回执，随后由 <see cref="ReadRawFrame"/> 收帧。</summary>
        public void StartScan()
        {
            Send(OfdrProtocolConstants.CmdStart);
        }

        /// <summary>观测一个静默窗口：窗口内无字节返回 true，收到任意字节返回 false。</summary>
        public bool AwaitQuiet()
        {
            long deadline = Now() + _quietWindowMs;
            while (Now() < deadline)
            {
                int n = _transport.Read(_scratch, 0, _scratch.Length, 20);
                if (n > 0) return false;
            }
            return true;
        }

        /// <summary>
        /// <c>STOP</c> 后必须先排空在途帧再判静默，否则一次 STOP 之后仍会收到若干整帧，造成误判。
        /// 排空后仍持续有数据才判"设备扫描不可控"（TBD-D13）。
        /// </summary>
        public void StopAndAwaitQuiet(int boundaryTimeoutMs = 2000)
        {
            Stop();
            if (AwaitQuiet()) return;

            bool foundBoundary;
            DrainToFrameBoundary(boundaryTimeoutMs, out foundBoundary);
            if (AwaitQuiet()) return;

            throw new OfdrException(ErrorClass.Device,
                "STOP 后仍有数据：设备处于不可控扫描状态（TBD-D13），需关闭自动远程控制并断开重连");
        }

        /// <summary>
        /// 排空到帧边界：丢弃在途数据，直到见到 <c>!</c> 且随后静默。
        /// 返回吞掉的字节数；未找到边界返回 false（调用方应按协议错误处理）。
        /// </summary>
        public long DrainToFrameBoundary(int maxMs, out bool foundBoundary)
        {
            foundBoundary = false;
            long total = 0;
            long deadline = Now() + maxMs;
            bool sawTerminator = false;

            while (Now() < deadline)
            {
                int n = _transport.Read(_scratch, 0, _scratch.Length, 20);
                if (n > 0)
                {
                    total += n;
                    for (int i = 0; i < n; i++)
                    {
                        if (_scratch[i] == OfdrProtocolConstants.FrameTerminator) sawTerminator = true;
                    }
                    // 每批数据之后重置静默窗口：只要还没见到 ! 就继续排空。
                }
                else if (sawTerminator && AwaitQuiet())
                {
                    foundBoundary = true;
                    break;
                }
            }
            return total;
        }

        /// <summary>
        /// 丢弃当前已在链路/缓冲中的字节，直到连续 quietMs 无新数据。
        /// 用于查询点数前清场：上一会话结束时若有在途帧，会把首字节混进 LENGTH 回执。
        /// </summary>
        public long DrainIncoming(int quietMs = 80)
        {
            long total = 0;
            long deadline = Now() + quietMs;
            while (Now() < deadline)
            {
                int n = _transport.Read(_scratch, 0, _scratch.Length, 30);
                if (n > 0)
                {
                    total += n;
                    deadline = Now() + quietMs;
                }
            }
            return total;
        }

        /// <summary>查询点数。<c>LENGTH</c> 必须裸发；回执为 5 字节纯数字，无结束符。</summary>
        public int QueryPointCount()
        {
            // 先清掉在途数据，避免残留帧首字节污染回执
            DrainIncoming();
            Send(OfdrProtocolConstants.CmdLength);

            byte[] buffer = new byte[OfdrProtocolConstants.LengthReplyBytes];
            int got = 0;
            long deadline = Now() + _commandTimeoutMs;
            while (got < buffer.Length && Now() < deadline)
            {
                int n = _transport.Read(buffer, got, buffer.Length - got, _commandTimeoutMs);
                if (n > 0) got += n;
            }

            if (got < buffer.Length)
            {
                throw new OfdrException(ErrorClass.Transport,
                    "LENGTH 无回执（收到 " + got + " 字节）：设备未就绪或远程采集引擎未运行");
            }

            string text = Encoding.ASCII.GetString(buffer, 0, got);
            int pointCount;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out pointCount))
            {
                throw new OfdrException(ErrorClass.Protocol, "LENGTH 回执不可解析：\"" + text + "\"");
            }
            if (!OfdrProtocolConstants.IsReadyPointCount(pointCount))
            {
                throw new OfdrException(ErrorClass.Device,
                    "设备未就绪（LENGTH=" + pointCount + "），拒绝开批");
            }
            return pointCount;
        }

        /// <summary>切换原始/结果帧模式；成功回执固定为 <c>SETOK</c>（5 字节）。</summary>
        public void SetRawData(bool enabled)
        {
            Send(enabled ? OfdrProtocolConstants.CmdRawDataOn : OfdrProtocolConstants.CmdRawDataOff);

            byte[] buffer = new byte[OfdrProtocolConstants.SetOkReplyBytes];
            int got = 0;
            long deadline = Now() + _commandTimeoutMs;
            while (got < buffer.Length && Now() < deadline)
            {
                int n = _transport.Read(buffer, got, buffer.Length - got, _commandTimeoutMs);
                if (n > 0) got += n;
            }

            string text = Encoding.ASCII.GetString(buffer, 0, got);
            if (text != OfdrProtocolConstants.ReplySetOk)
            {
                throw new OfdrException(
                    got == buffer.Length ? ErrorClass.Protocol : ErrorClass.Transport,
                    (enabled ? "RAW_DATA_ON" : "RAW_DATA_OFF") + " 回执异常：\"" + text + "\"");
            }
        }

        // ---------- 取帧 ----------

        /// <summary>
        /// 读取一帧原始曲线。帧边界只认 <c>!</c>，长度必须等于 <c>点数 × 10 + 1</c>，
        /// 否则判 invalidFrame（SRS §4.14 测量类）。
        /// </summary>
        public byte[] ReadRawFrame(int pointCount)
        {
            if (!OfdrProtocolConstants.IsReadyPointCount(pointCount))
            {
                throw new OfdrException(ErrorClass.Configuration, "点数码非法：" + pointCount);
            }

            int expected = OfdrProtocolConstants.FrameLength(pointCount);
            var buffer = new List<byte>(expected + 1024);
            long deadline = Now() + _rawFrameTimeoutMs;

            while (Now() < deadline)
            {
                int n = _transport.Read(_scratch, 0, _scratch.Length, 50);
                if (n <= 0) continue;

                buffer.AddRange(new ArraySegment<byte>(_scratch, 0, n));

                if (buffer.Count > expected * 2)
                {
                    throw new OfdrException(ErrorClass.Protocol,
                        "原始帧超长（已收 " + buffer.Count + " 字节，期望 " + expected + "），疑似未对齐帧边界");
                }

                int terminator = buffer.IndexOf(OfdrProtocolConstants.FrameTerminator);
                if (terminator < 0) continue;

                int frameLength = terminator + 1;
                if (frameLength != expected)
                {
                    throw new OfdrException(ErrorClass.Measurement,
                        "invalidFrame：帧长 " + frameLength + " ≠ 点数×10+1（" + expected + "）");
                }

                byte[] frame = new byte[expected];
                buffer.CopyTo(0, frame, 0, expected);
                return frame;
            }

            throw new OfdrException(ErrorClass.Transport,
                "原始帧读取超时（已收 " + buffer.Count + "/" + expected + " 字节）");
        }

        // ---------- 解析 ----------

        /// <summary>
        /// 把原始帧解析为电平数组（dB 量级相对值，非 dBm、非标定后回损）。
        /// 每个点占 10 字节：<c>%9.2f</c> + <c>\n</c>（末点 <c>\r</c>）。
        /// </summary>
        public static double[] ParseRawPoints(byte[] frame, int pointCount, out int failures)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            int expected = OfdrProtocolConstants.FrameLength(pointCount);
            if (frame.Length != expected)
            {
                throw new OfdrException(ErrorClass.Measurement,
                    "invalidFrame：帧长 " + frame.Length + " ≠ " + expected);
            }

            var values = new double[pointCount];
            failures = 0;

            for (int i = 0; i < pointCount; i++)
            {
                int offset = i * OfdrProtocolConstants.BytesPerPoint;
                string text = Encoding.ASCII.GetString(frame, offset, OfdrProtocolConstants.BytesPerPoint - 1).Trim();
                double value;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    values[i] = value;
                }
                else
                {
                    failures++;
                    values[i] = double.NaN;
                }
            }
            return values;
        }

        static long Now()
        {
            return Environment.TickCount64;
        }

        public void Dispose()
        {
            _transport.Dispose();
        }
    }
}
