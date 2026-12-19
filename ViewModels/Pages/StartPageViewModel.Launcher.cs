using CommunityToolkit.Mvvm.Input;
using System;
using TrustSP.Helpers;

namespace TrustSP.ViewModels.Pages
{
    public partial class StartPageViewModel
    {
        [RelayCommand]
        private void BrowseGamePath()
        {
            string? picked = _fileDialogService.PickOpenFile("可执行文件 (*.exe)|*.exe", title: "请选择白银之城启动器");
            if (!string.IsNullOrEmpty(picked)) GamePath = picked;
        }

        /// <summary>直启自动推导失败时的兜底：手动选择游戏本体 Shipping.exe（选完立即刷新推导结果并保存）。</summary>
        [RelayCommand]
        private void BrowseDirectGameExe()
        {
            string? picked = _fileDialogService.PickOpenFile("可执行文件 (*.exe)|*.exe", title: $"请选择游戏本体 {GameConstants.GameExe}");
            if (!string.IsNullOrEmpty(picked)) DirectGameExePath = picked;
        }

        [RelayCommand]
        private void AutoDetectGamePath()
        {
            var path = RegistryHelper.FindLauncherPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                GamePath = path;
                _logService.Log($"自动获取成功！启动器路径: {path}");
            }
            else
            {
                _logService.LogError("自动获取失败，注册表中未找到白银之城启动器，请手动浏览。");
            }
        }
    }
}