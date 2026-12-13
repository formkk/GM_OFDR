using System.Reflection;

namespace GmixCk.App.ViewModels
{
    /// <summary>GM-IX-CK 主窗口壳：只持有距离域曲线页与状态栏文本。</summary>
    public sealed class MainViewModel
    {
        public MainViewModel()
        {
            DeviceDebug = new DeviceDebugViewModel(AppPaths.SdkDirectory);

            SdkStatusText = AppPaths.SdkDirectory != null && AppPaths.CalibrationPath != null
                ? "SDK 就绪"
                : "SDK 缺失";
        }

        public DeviceDebugViewModel DeviceDebug { get; private set; }

        /// <summary>窗口右上角显示：软件名 + 程序集版本。</summary>
        public string VersionText { get; } = BuildVersionText();

        static string BuildVersionText()
        {
            Assembly assembly = typeof(MainViewModel).Assembly;
            System.Version v = assembly.GetName().Version;
            if (v == null) return "GM-IX-CK  v0.9";
            return "GM-IX-CK  v" + v.Major + "." + v.Minor;
        }

        /// <summary>SDK 与参考标定的就绪状态，显示在状态栏右侧。</summary>
        public string SdkStatusText { get; private set; }
    }
}
