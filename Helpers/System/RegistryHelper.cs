using Microsoft.Win32;
using System;
using System.IO;

namespace TrustSP.Helpers
{
    public static class RegistryHelper
    {
        public static string? FindLauncherPath()
        {
            string[] uninstallKeys =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            try
            {
                foreach (var keyPath in uninstallKeys)
                {
                    using var key = Registry.LocalMachine.OpenSubKey(keyPath);
                    if (key == null) continue;

                    foreach (var subKeyName in key.GetSubKeyNames())
                    {
                        using var subKey = key.OpenSubKey(subKeyName);
                        if (subKey == null) continue;

                        string displayName = subKey.GetValue("DisplayName")?.ToString() ?? "";
                        string installLocation = subKey.GetValue("InstallLocation")?.ToString() ?? "";
                        string uninstallString = subKey.GetValue("UninstallString")?.ToString() ?? "";

                        string combined = (displayName + installLocation + uninstallString).ToLower();
                        // 过滤条件：兼容旧版白银之城（NTE）与白银之城（Silver Palace）
                        bool isTarget = combined.Contains("neverness") || combined.Contains("nte")
                                     || combined.Contains("silver") || combined.Contains("palace")
                                     || combined.Contains("白银") || displayName.Contains("白银之城");
                        if (!isTarget) continue;

                        // 尝试从安装目录推导；白银之城启动器在版本子目录下（如 1.2.8.2416\）
                        if (!string.IsNullOrEmpty(installLocation))
                        {
                            foreach (var exe in GameConstants.LauncherExes)
                            {
                                string? found = FindExecutable(installLocation, exe);
                                if (found != null) return found;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 加入了权限提取器不会报错！
            }
            return null;
        }

        /// <summary>
        /// 在安装目录下查找启动器 exe：先看根目录，再看各一级子目录
        /// （白银之城形如 InstallLocation\1.2.8.2416\SilverPalaceLauncherCN.exe）。
        /// </summary>
        private static string? FindExecutable(string installLocation, string exeName)
        {
            string root = Path.Combine(installLocation, exeName);
            if (File.Exists(root)) return root;

            try
            {
                foreach (var dir in Directory.GetDirectories(installLocation))
                {
                    string candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // 目录不可读时忽略，继续找下一个注册表项
            }
            return null;
        }
    }
}