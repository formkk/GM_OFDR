using System;
using System.Globalization;
using System.IO;

namespace Detection.App.Ocs
{
    /// <summary>
    /// 轻量运行日志：按天写到 %LOCALAPPDATA%\GM-IX-OCS\logs\gmix-ocs-yyyyMMdd.log。
    /// 只记录诊断信息，不进入界面；写盘失败不影响采集主流程。
    /// </summary>
    internal static class AppLog
    {
        static readonly object _gate = new object();
        static string _date;
        static string _path;

        public static void Write(string message)
        {
            try
            {
                lock (_gate)
                {
                    string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    if (_path == null || _date != today)
                    {
                        string directory = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "GM-IX-OCS", "logs");
                        Directory.CreateDirectory(directory);
                        _path = Path.Combine(directory, "gmix-ocs-" + today + ".log");
                        _date = today;
                    }

                    File.AppendAllText(_path,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                        + "  " + message + Environment.NewLine);
                }
            }
            catch (Exception)
            {
                // 日志写失败不影响采集；不在这里再次提示，避免噪声。
            }
        }
    }
}
