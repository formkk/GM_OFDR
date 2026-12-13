using System;

namespace Detection.Vendor
{
    /// <summary>
    /// LGA50 字节流传输抽象：真实 TCP 与测试脚本共此接口（SDD §3.2）。
    /// 协议无帧头、无结束符，因此接口只暴露字节读写与可用量，帧边界由 <see cref="OfdrClient"/> 判定。
    /// 约定：读超时返回 0（不抛异常）；连接级故障抛 <see cref="OfdrException"/>（Transport）。
    /// </summary>
    public interface IOfdrTransport : IDisposable
    {
        bool IsConnected { get; }

        /// <summary>当前可读字节数；连接已断返回 0。</summary>
        int Available { get; }

        void Connect();

        void Close();

        /// <summary>写入 ASCII 指令（无换行、无结束符）。</summary>
        void Write(string command);

        /// <summary>读最多 <paramref name="count"/> 字节；超时无数据返回 0。</summary>
        int Read(byte[] buffer, int offset, int count, int timeoutMs);
    }
}
