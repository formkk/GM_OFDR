using System;
using GmixLx.Vendor;

namespace GmixLx.Orchestration
{
    /// <summary>
    /// 两台 OCS 的切路控制器：1×8 选通 IN 通道，8×8 把 IN 输入路由到 OUT 输出。
    /// 只做设备切路，不参与曲线采集；App 只依赖本类，不接触 Vendor（分层约束）。
    /// </summary>
    public sealed class OcsRouteController : IDisposable
    {
        readonly Ocs1x8Client _ocs1x8;
        readonly Ocs8x8Client _ocs8x8;
        bool _disposed;

        OcsRouteController(Ocs1x8Client ocs1x8, Ocs8x8Client ocs8x8)
        {
            _ocs1x8 = ocs1x8;
            _ocs8x8 = ocs8x8;
        }

        /// <summary>打开 1×8 与 8×8 串口；任一失败时释放已打开的资源并抛出。</summary>
        public static OcsRouteController Open(string port1x8, string port8x8)
        {
            if (string.IsNullOrWhiteSpace(port1x8))
                throw new ArgumentException("1×8 串口不能为空", "port1x8");
            if (string.IsNullOrWhiteSpace(port8x8))
                throw new ArgumentException("8×8 串口不能为空", "port8x8");

            var ocs1x8 = new Ocs1x8Client(
                new OcsSerialTransport(port1x8.Trim(), OcsProtocolConstants.BaudRate1x8), 300);
            var ocs8x8 = new Ocs8x8Client(
                new OcsSerialTransport(port8x8.Trim(), OcsProtocolConstants.BaudRate8x8), 300);

            try
            {
                ocs1x8.Open();
                ocs8x8.Open();
            }
            catch
            {
                ocs1x8.Dispose();
                ocs8x8.Dispose();
                throw;
            }

            return new OcsRouteController(ocs1x8, ocs8x8);
        }

        /// <summary>
        /// 切路：1×8 选通 <paramref name="inChannel"/>，8×8 将同一输入路由到 <paramref name="outChannel"/>。
        /// 8×8 使用整矩阵命令，只连通当前一路，避免单路命令静默清掉其它路径。
        /// </summary>
        public void Apply(int inChannel, int outChannel)
        {
            if (_disposed) throw new ObjectDisposedException("OcsRouteController");
            if (inChannel < 1 || inChannel > OcsProtocolConstants.InputCount8x8)
                throw new ArgumentOutOfRangeException("inChannel", inChannel, "IN 通道必须在 1~8");
            if (outChannel < 1 || outChannel > OcsProtocolConstants.MaxChannel)
                throw new ArgumentOutOfRangeException("outChannel", outChannel, "OUT 通道必须在 1~8");

            _ocs1x8.SetOutput(inChannel);

            var matrix = new int[OcsProtocolConstants.InputCount8x8];
            matrix[inChannel - 1] = outChannel;
            _ocs8x8.SetMatrix(matrix);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _ocs1x8.Dispose();
            _ocs8x8.Dispose();
        }
    }
}
