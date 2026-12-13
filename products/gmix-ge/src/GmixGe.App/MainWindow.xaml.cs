using System;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmixGe.App
{
    public partial class MainWindow : Window
    {
        /// <summary>映讯 GM-IX 设备固定地址（UDP 10086），仅用于界面连通性指示。</summary>
        const string DeviceAddress = "192.168.1.199";

        public MainWindow()
        {
            InitializeComponent();
            ApplyCanvasSize();

            VersionText.Text = BuildVersionText();

            ClockText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += delegate { ClockText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); };
            clock.Start();

            // 设备连通状态：SDK 路径齐备且设备地址可 ping 通才显示“设备就绪”，每 10 s 刷新。
            _ = UpdateDeviceStatusAsync();
            var device = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            device.Tick += async delegate { await UpdateDeviceStatusAsync(); };
            device.Start();
        }

        /// <summary>
        /// 设计画布按主屏工作区比例选择：16:9 用 1600×900，3:2 用 1200×800。
        /// 由 Viewbox 等比缩放，两种主机都满屏显示、不出现大幅黑边或拉伸。
        /// </summary>
        void ApplyCanvasSize()
        {
            Rect workArea = SystemParameters.WorkArea;
            bool wide = workArea.Width >= workArea.Height * 1.65;
            DesignCanvas.Width = wide ? 1600 : 1200;
            DesignCanvas.Height = wide ? 900 : 800;
        }

        async System.Threading.Tasks.Task UpdateDeviceStatusAsync()
        {
            // 连通性只取决于 SDK 目录与设备是否可达；标定文件缺失只影响显示偏移，不参与连通判定。
            // 判定顺序：最近采集 > ARP 邻居（设备不回 ICMP 也可见）> ping > 历史采集记录。
            bool sdkReady = AppPaths.SdkDirectory != null;
            bool calibrationReady = AppPaths.CalibrationPath != null;
            bool recentFrame = DeviceStatus.HasRecentFrame(TimeSpan.FromSeconds(10));

            bool? arp = null;
            bool pingOk = false;
            if (sdkReady && !recentFrame)
            {
                arp = DeviceStatus.IsInNeighborTable(DeviceAddress);
                if (arp != true)
                {
                    try
                    {
                        using (var ping = new Ping())
                        {
                            PingReply reply = await ping.SendPingAsync(DeviceAddress, 800);
                            pingOk = reply != null && reply.Status == IPStatus.Success;
                        }
                    }
                    catch (Exception)
                    {
                        pingOk = false;
                    }

                    // ping 会触发同二层 ARP；失败后复查邻居表，设备不回 ICMP 也能确认在线。
                    if (!pingOk)
                    {
                        bool? again = DeviceStatus.IsInNeighborTable(DeviceAddress);
                        if (again.HasValue) arp = again;
                    }
                }
            }

            bool present = pingOk || arp == true;
            // ARP 查询不可用（null）时，允许用“本进程曾成功采集”兜底，避免误报未连接。
            bool connected = sdkReady && (recentFrame || present
                || (arp == null && DeviceStatus.HasEverFrame));

            DeviceStatusText.Text = connected ? "设备就绪" : "设备未连接";
            Brush statusBrush = (Brush)FindResource(connected ? "SuccessBrush" : "WarningBrush");
            DeviceStatusText.Foreground = statusBrush;
            DeviceStatusLamp.Fill = statusBrush;
            DeviceStatusBadge.ToolTip = !sdkReady
                ? "未找到厂商 SDK 目录（references/YinXun_2/customer）"
                : recentFrame
                    ? "最近 10 s 内有成功采集" + (calibrationReady ? "" : "；参考标定文件缺失，显示偏移按 0 处理")
                    : pingOk
                        ? "ping " + DeviceAddress + " 成功（尚未采集）"
                        : arp == true
                            ? "设备在同一二层可见（ARP；不回 ping 也判在线）"
                            : connected
                                ? "上次成功采集 " + DeviceStatus.LastFrameLocalTime.ToString("HH:mm:ss")
                                    + "；ARP 查询不可用，按历史连通判定"
                                : "ARP 与 ping " + DeviceAddress + " 均无响应（采集成功也会显示就绪）";
        }

        static string BuildVersionText()
        {
            Assembly assembly = typeof(MainWindow).Assembly;
            string version = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrWhiteSpace(version))
            {
                Version v = assembly.GetName().Version;
                version = v == null ? "1.0.0" : v.ToString(3);
            }
            int plus = version.IndexOf('+');
            if (plus > 0) version = version.Substring(0, plus);
            return "v" + version;
        }
    }
}
