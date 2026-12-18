using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Diagnostics;
using TrustSP.Models;
using TrustSP.Helpers;
using TrustSP.Services.Implementations;
using TrustSP.Services.Interfaces;
using System.IO;
using System.Threading.Tasks;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>
    /// 快捷键设置页：纯壳。树、注册、落盘、路由全部由 HotkeyCoordinatorService 持有。
    /// </summary>
    public partial class HotKeySettingsPageViewModel : ObservableObject
    {
        private readonly HotkeyCoordinatorService _coordinator;
        private readonly IDialogService _dialog;
        private readonly IFileDialogService _fileDialog;

        /// <summary>同一棵树：显示/改键/切类型直接落在 Coordinator 的模型上</summary>
        public ObservableCollection<HotKeySettingModel> HotKeys => _coordinator.HotKeys;

        /// <summary>一键切换按钮的当前状态：true=已有全局热键（按钮显示「一键监听」），false=全为键鼠监听（显示「一键全局」）</summary>
        public bool HasAnyGlobalHotKey => _coordinator.HasAnyGlobalHotKey();

        /// <summary>一键切换按钮文字：跟随 HasAnyGlobalHotKey 翻转，走翻译表</summary>
        public string ToggleAllTypeText => TranslationService.Instance[
            HasAnyGlobalHotKey ? "一键监听" : "一键全局"];

        /// <summary>一键切换按钮提示：说明点击后的动作</summary>
        public string ToggleAllTypeToolTip => TranslationService.Instance[
            HasAnyGlobalHotKey ? "点击后把所有快捷键切回键鼠监听" : "点击后把所有快捷键切成全局热键（长按类除外）"];

        public HotKeySettingsPageViewModel(
            HotkeyCoordinatorService coordinator,
            IDialogService dialog,
            IFileDialogService fileDialog)
        {
            _coordinator = coordinator;
            _dialog = dialog;
            _fileDialog = fileDialog;

            // 语言切换后刷新一键按钮的文字/提示（TranslationService 在 LoadLanguage 末尾发 RefreshTrigger）
            TranslationService.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TranslationService.RefreshTrigger))
                {
                    OnPropertyChanged(nameof(ToggleAllTypeText));
                    OnPropertyChanged(nameof(ToggleAllTypeToolTip));
                }
            };
        }

        /// <summary>
        /// 一键切换：当前含全局热键 → 全部切回键鼠监听；否则 → 全部切成全局热键。
        /// 目标按 A 方案判定（任一项为全局即视为全局态）。长按类自动跳过。
        /// </summary>
        [RelayCommand]
        private void ToggleAllType()
        {
            var target = HasAnyGlobalHotKey
                ? HotKeyTypeEnum.KeyboardMonitor
                : HotKeyTypeEnum.GlobalRegister;
            _coordinator.SwitchAllHotKeyType(target);
            OnPropertyChanged(nameof(HasAnyGlobalHotKey));
            OnPropertyChanged(nameof(ToggleAllTypeText));
            OnPropertyChanged(nameof(ToggleAllTypeToolTip));
        }

        // 打开 HTML 说明文档
        [RelayCommand]
        private async Task OpenHotkeyDoc()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Docs", "Web", "Nte_Hotkey.html");
                if (!File.Exists(path))
                {
                    await _dialog.ShowInfoAsync("提示", $"未找到说明文档：\n{path}\n请检查文件是否随软件打包。");
                    return;
                }
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                await _dialog.ShowInfoAsync("错误", $"打开文档失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 两态互切：键鼠监听 ⇄ 全局热键，无限循环，不经过“无”。
        /// 已绑定的按键保留不变（ PropertyChanged → Coordinator 自动落盘+重注册）。
        /// </summary>
        [RelayCommand]
        private void SwitchType(HotKeySettingModel model)
        {
            if (model == null) return;

            // 长按功能锁死键鼠监听（按钮已禁用，此处双保险）
            if (!model.AllowGlobal)
            {
                model.HotKeyType = HotKeyTypeEnum.KeyboardMonitor;
                return;
            }

            model.HotKeyType = model.HotKeyType == HotKeyTypeEnum.KeyboardMonitor ? HotKeyTypeEnum.GlobalRegister : HotKeyTypeEnum.KeyboardMonitor;
        }
    }
}
