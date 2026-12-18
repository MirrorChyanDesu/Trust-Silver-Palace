using Microsoft.Win32;
using System;
using System.Diagnostics;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// Win11「窗口游戏优化」兼容修复。
    ///
    /// 根因：SwapEffectUpgradeEnable=1（Win11 默认开启）会把窗口化游戏自动升级为
    /// 翻转（flip）呈现模型，GDI 重定向表面不再随游戏画面更新 ——
    /// BitBlt（窗口 DC 直读）和 DWM 共享表面（DwmGetDxSharedSurface）读的都是这张表，
    /// 于是都只截到第一帧；WGC 走 DWM 合成通道不受影响。
    ///
    /// 修复：向 HKCU\Software\Microsoft\DirectX\UserGpuPreferences 的
    /// DirectXUserGlobalSettings 追加 SwapEffectUpgradeEnable=0，关闭自动升级。
    /// ★ 必须在游戏启动前写入才生效；对整台机器的窗口化游戏生效。
    /// 如重启游戏后仍只有一帧，说明游戏原生即为翻转呈现，这两档无能为力，请改用 WGC。
    /// </summary>
    public static class BitBltRegistryHelper
    {
        public static bool TrySetDirectXUserGlobalSettings()
        {
            try
            {
                const string keyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
                const string valueName = "DirectXUserGlobalSettings";
                const string settingName = "SwapEffectUpgradeEnable";
                const string settingData = "SwapEffectUpgradeEnable=0";

                using var key = Registry.CurrentUser.CreateSubKey(keyPath);
                if (key == null) return false;

                var existingValue = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (existingValue is not null and not string) return false;

                var valueData = existingValue as string ?? string.Empty;
                var settings = valueData.Split(';');
                var found = false;
                for (var i = 0; i < settings.Length; i++)
                {
                    var separatorIndex = settings[i].IndexOf('=');
                    if (separatorIndex < 0 || !string.Equals(settings[i][..separatorIndex].Trim(), settingName, StringComparison.Ordinal))
                        continue;
                    settings[i] = settingData;
                    found = true;
                }

                valueData = found
                    ? string.Join(";", settings)
                    : valueData + (valueData.Length > 0 && !valueData.EndsWith(';') ? ";" : string.Empty) + settingData + ";";

                if (valueData != existingValue as string)
                {
                    var valueKind = existingValue is string ? key.GetValueKind(valueName) : RegistryValueKind.String;
                    key.SetValue(valueName, valueData, valueKind);
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
                return false;
            }
        }
    }
}
