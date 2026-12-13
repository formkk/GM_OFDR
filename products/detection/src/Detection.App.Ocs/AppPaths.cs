using System;
using System.IO;

namespace Detection.App.Ocs
{
    /// <summary>
    /// 仓库内相对路径解析：从 exe 目录逐级向上找，命中第一个存在项；找不到返回 null，
    /// 由调用方按 WinForms 版文案报错，不做静默兜底。
    /// </summary>
    internal static class AppPaths
    {
        /// <summary>厂商 SDK 目录（相对仓库根）。</summary>
        public const string SdkRelativePath = "references/YinXun_2/customer";

        /// <summary>参考标定文件（相对仓库根）。</summary>
        public const string CalibrationRelativePath = "products/detection/config/yinxun2_reference_calibration.json";

        /// <summary>跳线 PUF 模型（相对仓库根）。</summary>
        public const string PufModelRelativePath = "products/detection/config/puf_apc_v1.json";

        /// <summary>raw patch PUF 模型（相对仓库根）；存在时优先于 CNN 模型。</summary>
        public const string PufRawModelRelativePath = "products/detection/config/puf_apc_raw_v1.json";

        public static string SdkDirectory
        {
            get { return Resolve(SdkRelativePath); }
        }

        public static string CalibrationPath
        {
            get { return Resolve(CalibrationRelativePath); }
        }

        public static string PufModelPath
        {
            get { return Resolve(PufModelRelativePath); }
        }

        public static string PufRawModelPath
        {
            get { return Resolve(PufRawModelRelativePath); }
        }

        public static string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim();

            if (Path.IsPathRooted(path))
            {
                return File.Exists(path) || Directory.Exists(path) ? path : null;
            }

            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, path);
                if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            return null;
        }
    }
}
