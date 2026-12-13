using System;
using System.Collections.Generic;
using System.Text;
using Detection.Vendor;

namespace Detection.Tests
{
    /// <summary>
    /// 脚本化 LGA50 字节流：按队列投喂数据、记录写入指令，用于离线回放协议时序（无需真机）。
    /// </summary>
    internal sealed class ScriptedOfdrTransport : IOfdrTransport
    {
        readonly Queue<byte[]> _incoming = new Queue<byte[]>();
        byte[] _current;
        int _offset;

        public readonly List<string> Writes = new List<string>();

        /// <summary>写在指令之后自动追加的回执（模拟设备回包）。</summary>
        public readonly Dictionary<string, string> Replies = new Dictionary<string, string>();

        public int ReadCalls;

        /// <summary>为 true 时永远有数据可读（模拟设备不可控的持续推流）。</summary>
        public bool EndlessStream;

        public bool ThrowOnConnect;

        public bool IsConnected { get; private set; }

        public int Available
        {
            get
            {
                int rest = _current == null ? 0 : _current.Length - _offset;
                return rest;
            }
        }

        public void Enqueue(string ascii)
        {
            Enqueue(Encoding.ASCII.GetBytes(ascii));
        }

        public void Enqueue(byte[] bytes)
        {
            if (bytes != null && bytes.Length > 0) _incoming.Enqueue(bytes);
        }

        public void Connect()
        {
            if (ThrowOnConnect) throw new OfdrException(Detection.Core.ErrorClass.Transport, "模拟连接失败");
            IsConnected = true;
        }

        public void Close()
        {
            IsConnected = false;
        }

        public void Write(string command)
        {
            Writes.Add(command);
            string reply;
            if (Replies.TryGetValue(command, out reply)) Enqueue(reply);
        }

        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            ReadCalls++;
            if (_current == null || _offset >= _current.Length)
            {
                if (_incoming.Count == 0)
                {
                    if (!EndlessStream) return 0;
                    _current = Encoding.ASCII.GetBytes("   2.170690\n -74.858528\r!");
                    _offset = 0;
                }
                else
                {
                    _current = _incoming.Dequeue();
                    _offset = 0;
                }
            }

            int available = _current.Length - _offset;
            int take = Math.Min(count, available);
            Array.Copy(_current, _offset, buffer, offset, take);
            _offset += take;
            return take;
        }

        public void Dispose()
        {
            Close();
        }
    }
}
