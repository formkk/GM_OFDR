using System;
using System.Net;
using System.Runtime.InteropServices;

namespace GmixGe.App
{
    /// <summary>
    /// 进程内设备连通状态：采集成功即视为连通，供标题栏指示使用。
    /// 只看 ping 会出现“能采集却显示未连接”的误判（设备可能不回 ICMP 或 IP 变更）；
    /// 空闲时再查同二层 ARP 邻居表——ARP 可见说明设备物理在线，不依赖 ICMP。
    /// </summary>
    internal static class DeviceStatus
    {
        static DateTime _lastFrameUtc = DateTime.MinValue;

        /// <summary>每次渲染新帧时调用（采集成功的直接证据）。</summary>
        public static void MarkFrame()
        {
            _lastFrameUtc = DateTime.UtcNow;
        }

        /// <summary>窗口期内是否有成功采集。</summary>
        public static bool HasRecentFrame(TimeSpan window)
        {
            return _lastFrameUtc != DateTime.MinValue && DateTime.UtcNow - _lastFrameUtc <= window;
        }

        /// <summary>本进程内是否成功采集过（用于“空闲但曾连通”的判定）。</summary>
        public static bool HasEverFrame
        {
            get { return _lastFrameUtc != DateTime.MinValue; }
        }

        /// <summary>最近一次成功采集的本地时间；从未采集返回 <see cref="DateTime.MinValue"/>。</summary>
        public static DateTime LastFrameLocalTime
        {
            get { return _lastFrameUtc == DateTime.MinValue ? DateTime.MinValue : _lastFrameUtc.ToLocalTime(); }
        }

        /// <summary>
        /// 查询 IPv4 ARP 邻居表：true = 同二层可见，false = 不存在，null = 查询失败（无法判断）。
        /// 设备通常不回 ICMP，ping 失败不代表离线；ARP 由 ping 触发后可反映真实链路状态。
        /// </summary>
        public static bool? IsInNeighborTable(string address)
        {
            IPAddress target;
            if (!IPAddress.TryParse(address, out target)) return null;
            if (target.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;

            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return null;

            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpNetTable(buffer, ref size, false) != 0) return null;

                int rows = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf<MibIpNetRow>();
                uint wanted = BitConverter.ToUInt32(target.GetAddressBytes(), 0);
                for (int i = 0; i < rows; i++)
                {
                    MibIpNetRow row = Marshal.PtrToStructure<MibIpNetRow>(
                        IntPtr.Add(buffer, 4 + i * rowSize));
                    // dwType = 2 表示无效行；dpPhysAddrLen 为 0 表示尚未解析出 MAC。
                    if (row.Address == wanted && row.PhysAddrLen > 0 && row.Type != 2) return true;
                }
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [DllImport("iphlpapi.dll")]
        static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

        [StructLayout(LayoutKind.Sequential)]
        struct MibIpNetRow
        {
            public int Index;
            public int PhysAddrLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public byte[] PhysAddr;
            public uint Address;
            public int Type;
        }
    }
}
