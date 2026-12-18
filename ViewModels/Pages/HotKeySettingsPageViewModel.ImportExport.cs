using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;
using System.Threading.Tasks;
using TrustSP.Services.Implementations;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>
    /// 快捷键设置页 VM —— 导入/导出/重置 部分。
    /// 备份目录：UserData\HotKeys\，默认文件名 HotKeys0.json ~ HotKeys999.json（导出自动取第一个未占用编号）。
    /// 弹窗统一走项目封装：IDialogService / IFileDialogService（字段声明与构造注入在主文件）。
    /// </summary>
    public partial class HotKeySettingsPageViewModel
    {
        /// <summary>导出：默认落到 UserData\HotKeys\HotKeys{n}.json，保存框可改名/换位置。</summary>
        [RelayCommand]
        private async Task ExportHotKeys()
        {
            try
            {
                string defaultPath = _coordinator.NextDefaultExportPath(); // 同时确保目录存在
                string? chosen = _fileDialog.PickSaveFile(
                    "快捷键备份 (*.json)|*.json",
                    Path.GetFileName(defaultPath),
                    Path.GetDirectoryName(defaultPath));
                if (string.IsNullOrEmpty(chosen)) return; // 用户取消

                _coordinator.ExportHotKeys(chosen);
                await _dialog.ShowInfoAsync("导出快捷键", $"已导出到：\n{chosen}");
            }
            catch (Exception ex)
            {
                await _dialog.ShowInfoAsync("导出快捷键", $"导出失败：{ex.Message}");
            }
        }

        /// <summary>导入：替换语义（先清空现有全部绑定，再按文件恢复），导入前二次确认。</summary>
        [RelayCommand]
        private async Task ImportHotKeys()
        {
            try
            {
                Directory.CreateDirectory(HotkeyCoordinatorService.HotKeysDirectory);
                string? chosen = _fileDialog.PickOpenFile(
                    "快捷键备份 (*.json)|*.json",
                    HotkeyCoordinatorService.HotKeysDirectory);
                if (string.IsNullOrEmpty(chosen)) return; // 用户取消

                bool ok = await _dialog.ShowConfirmAsync("导入快捷键",
                    "导入将替换当前全部快捷键绑定，是否继续？\n（建议先【导出快捷键】备份当前配置）");
                if (!ok) return;

                var (applied, skipped) = _coordinator.ImportHotKeys(chosen);
                await _dialog.ShowInfoAsync("导入快捷键",
                    $"导入完成：应用 {applied} 条" +
                    (skipped > 0 ? $"，跳过/冲突清空 {skipped} 条（详见日志）" : ""));
            }
            catch (Exception ex)
            {
                await _dialog.ShowInfoAsync("导入快捷键",
                    $"导入失败：{ex.Message}\n（所选文件可能不是快捷键备份）");
            }
        }

        /// <summary>重置：清空全部快捷键绑定（键位类型保留）。清空前二次确认。</summary>
        [RelayCommand]
        private async Task ResetHotKeys()
        {
            try
            {
                bool ok = await _dialog.ShowConfirmAsync("重置快捷键",
                    "确定清空全部快捷键绑定？\n此操作不可撤销，建议先【导出快捷键】备份。");
                if (!ok) return;

                int n = _coordinator.ClearAllHotKeys();
                await _dialog.ShowInfoAsync("重置快捷键", $"已清空 {n} 条绑定");
            }
            catch (Exception ex)
            {
                await _dialog.ShowInfoAsync("重置快捷键", $"重置失败：{ex.Message}");
            }
        }
    }
}
