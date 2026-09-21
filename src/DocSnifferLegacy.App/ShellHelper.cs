using System;
using System.Diagnostics;
using System.IO;

namespace DocSnifferLegacy.App
{
    /// <summary>与系统外壳交互的小工具：在资源管理器中打开目录。</summary>
    internal static class ShellHelper
    {
        /// <summary>
        /// 在资源管理器中打开指定目录；目录不存在时先创建。
        /// </summary>
        public static void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("目录路径为空。");

            string full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) Directory.CreateDirectory(full);

            // 去掉结尾的反斜杠，避免 \" 被资源管理器误解析为转义引号
            string target = full.TrimEnd('\\', '/');
            var psi = new ProcessStartInfo("explorer.exe", "\"" + target + "\"");
            Process.Start(psi);
        }
    }
}
