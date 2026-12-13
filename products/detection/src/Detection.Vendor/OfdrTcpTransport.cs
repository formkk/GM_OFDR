using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using Detection.Core;

namespace Detection.Vendor
{
    /// <summary>
    /// LGA50-D 的 TCP 传输实现。设备为纯 TCP、无认证、无 TLS（协议分析 §2）。
    /// 断连/写失败映射为 <see cref="ErrorClass.Transport"/>；读超时按接口约定返回 0。
    /// </summary>
    public sealed class OfdrTcpTransport : IOfdrTransport
    {
        readonly string _host;
        readonly int _port;
        TcpClient _client;
        NetworkStream _stream;

        public OfdrTcpTransport(string host, int port)
        {
            if (string.IsNullOrEmpty(host)) throw new ArgumentException("host 为空", "host");
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException("port");
            _host = host;
            _port = port;
        }

        public bool IsConnected
        {
            get { return _client != null && _client.Connected; }
        }

        public int Available
        {
            get
            {
                try { return _stream == null ? 0 : _client.Available; }
                catch (Exception) { return 0; }
            }
        }

        public void Connect()
        {
            Close();
            try
            {
                _client = new TcpClient();
                _client.NoDelay = true;
                _client.Connect(_host, _port);
                _stream = _client.GetStream();
            }
            catch (Exception ex)
            {
                Close();
                throw new OfdrException(ErrorClass.Transport,
                    string.Format("连接 LGA50 失败：{0}:{1} — {2}", _host, _port, ex.Message), ex);
            }
        }

        public void Close()
        {
            try { if (_stream != null) _stream.Dispose(); } catch (Exception) { }
            try { if (_client != null) _client.Close(); } catch (Exception) { }
            _stream = null;
            _client = null;
        }

        public void Write(string command)
        {
            if (_stream == null) throw new OfdrException(ErrorClass.Transport, "未连接，无法发送指令");
            byte[] bytes = Encoding.ASCII.GetBytes(command);
            try
            {
                _stream.Write(bytes, 0, bytes.Length);
                _stream.Flush();
            }
            catch (Exception ex)
            {
                throw new OfdrException(ErrorClass.Transport, "发送指令失败：" + command + " — " + ex.Message, ex);
            }
        }

        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            if (_stream == null) return 0;
            int previous = _client.ReceiveTimeout;
            try
            {
                // 阻塞到 timeoutMs：设备握手与帧数据都可能晚于建连到达。
                long deadline = Environment.TickCount64 + timeoutMs;
                while (Environment.TickCount64 < deadline)
                {
                    if (_client.Available > 0)
                    {
                        return _stream.Read(buffer, offset, count);
                    }
                    System.Threading.Thread.Sleep(1);
                }
                return 0;
            }
            catch (IOException)
            {
                // 读超时在 NetworkStream 上表现为 IOException；按接口约定返回 0 由上层判超时。
                return 0;
            }
            catch (Exception ex)
            {
                throw new OfdrException(ErrorClass.Transport, "读取失败：" + ex.Message, ex);
            }
            finally
            {
                try { _client.ReceiveTimeout = previous; } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            Close();
        }
    }
}
