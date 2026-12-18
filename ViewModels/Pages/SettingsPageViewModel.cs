using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using TrustSP.Helpers;
using TrustSP.Models;
using TrustSP.Models.Fonts;
using TrustSP.Models.Update;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Windows;
using TrustSP.Views.Windows;
using Wpf.Ui.Appearance;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>
    /// 设置页的 ViewModel。
    /// </summary>
    public partial class SettingsPageViewModel : ObservableObject, IDisposable
    {
        private readonly IConfigService _configService;
        private readonly ILogService _logService;
        private readonly UpdateService _updateService;
        private readonly IStartupService _startupService;
        private readonly IDialogService _dialogService;
        private readonly IWindowService _windowService;
        private readonly IFontService _fontService;
        private readonly IFontDownloadService _fontDownloadService;

        /// <summary>当前配置实例。</summary>
        public AppConfig Config { get; set; }

        public string[] Languages { get; } = { "简体中文", "繁體中文", "English", "日本語", "한국어" };
        public string[] Themes { get; } = { "浅色", "深色", "跟随系统" };

        /// <summary>开机自启是否已启用。</summary>
        [ObservableProperty] private bool _isAutoStartEnabled;

        [ObservableProperty] private IReadOnlyList<UiFontInfo> _uiFonts = Array.Empty<UiFontInfo>();
        [ObservableProperty] private UiFontInfo? _selectedUiFont;

        private bool _isInitializing;

        public SettingsPageViewModel(
            IConfigService configService,
            ILogService logService,
            UpdateService updateService,
            IStartupService startupService,
            IDialogService dialogService,
            IWindowService windowService,
            IFontService fontService,
            IFontDownloadService fontDownloadService)
        {
            _configService = configService;
            _logService = logService;
            _updateService = updateService;
            _startupService = startupService;
            _dialogService = dialogService;
            _windowService = windowService;
            _fontService = fontService;
            _fontDownloadService = fontDownloadService;

            Config = _configService.Load();
            Config.PropertyChanged += Config_PropertyChanged;

            _isInitializing = true;
            IsAutoStartEnabled = _startupService.IsEnabled();

            UiFonts = _fontService.GetFonts();
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == Config.UiFontId)
                             ?? UiFonts.FirstOrDefault(f => f.Id == "system");

            _isInitializing = false;
        }

        private void Config_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            _configService.Save(Config);

            if (e.PropertyName == nameof(AppConfig.UiLanguage))
            {
                WeakReferenceMessenger.Default.Send(new LanguageChangedMessage { NewLanguage = Config.UiLanguage });
            }
            else if (e.PropertyName == nameof(AppConfig.AppTheme))
            {
                ApplyTheme(Config.AppTheme);
            }
            else if (e.PropertyName == nameof(AppConfig.AutoStartEngineOnLogin))
            {
                if (_startupService.IsEnabled())
                {
                    _startupService.Disable();
                    _startupService.Enable();
                    _logService.Log("[设置] 自启模式已切换，已重新写入计划任务。");
                }
            }
        }

        private void ApplyTheme(string themeName)
        {
            try
            {
                if (themeName == "浅色") { ApplicationThemeManager.Apply(ApplicationTheme.Light); }
                else if (themeName == "深色") { ApplicationThemeManager.Apply(ApplicationTheme.Dark); }
                else { ApplicationThemeManager.Apply(ApplicationTheme.Unknown); }
            }
            catch { }
        }

        partial void OnSelectedUiFontChanged(UiFontInfo? value)
        {
            if (_isInitializing || value is null) return;

            string actual = _fontService.ApplyFont(value.Id);
            Config.UiFontId = actual;

            if (actual != value.Id)
            {
                _ = _dialogService.ShowInfoAsync("字体不可用", "所选字体文件缺失或无法读取，已自动回退。");
                SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == actual);
            }
        }

        [RelayCommand]
        private void OpenFontFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _fontService.FontsDirectory,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                _logService.LogError($"[字体] 打开字体目录失败: {ex.Message}");
            }
        }

        // 从 GitHub 下载字体包 → 自动解压 → 关窗后刷新列表
        [RelayCommand]
        private void DownloadFont()
        {
            var vm = new FontDownloadWindowViewModel(_fontDownloadService);
            var win = new FontDownloadWindow(vm, _logService);
            win.ShowDialog();
            RefreshFonts();
        }

        [RelayCommand]
        private async Task DeleteFontAsync()
        {
            var font = SelectedUiFont;
            if (font?.CanDelete != true) return;

            if (!await _dialogService.ShowConfirmAsync(
                    "删除字体", $"确定删除「{font.DisplayName}」吗？该操作不可恢复。"))
                return;

            _fontService.DeleteFont(font.Id);
            RefreshFonts();
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == "system");
        }

        [RelayCommand]
        private void ResetFont()
        {
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == "system");
        }

        private void RefreshFonts()
        {
            UiFonts = _fontService.GetFonts();
            OnPropertyChanged(nameof(UiFonts));
        }

        [RelayCommand]
        private async Task CheckUpdateAsync()
        {
            try
            {
                var result = await _updateService.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Manual, Channel = UpdateChannel.Stable });
                await HandleUpdateResultAsync(result);
            }
            catch (Exception ex)
            {
                await _dialogService.ShowInfoAsync("检查更新失败", ex.Message);
            }
        }

        [RelayCommand]
        private async Task CheckBetaUpdateAsync()
        {
            bool confirmed = await _dialogService.ShowConfirmAsync(
                "警告", "测试版非常不稳定，请谨慎选择更新！\n\n是否继续检查测试版？");
            if (!confirmed) return;

            try
            {
                var result = await _updateService.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Manual, Channel = UpdateChannel.Alpha });
                await HandleUpdateResultAsync(result);
            }
            catch (Exception ex)
            {
                await _dialogService.ShowInfoAsync("检查更新失败", ex.Message);
            }
        }

        [RelayCommand]
        private void ShowAbout()
        {
            _windowService.ShowAboutWindow();
        }

        private async Task HandleUpdateResultAsync(UpdateCheckResult result)
        {
            if (!result.NeedPrompt)
            {
                if (result.ShowUpToDateMessage)
                {
                    await _dialogService.ShowInfoAsync("提示", $"当前已是最新版本！({result.CurrentVersion})");
                }
                return;
            }

            var vm = new CheckUpdateWindowViewModel(result, _updateService, _configService, _dialogService);
            _windowService.ShowUpdateWindow(vm);
        }

        public void Dispose()
        {
            Config.PropertyChanged -= Config_PropertyChanged;
        }
    }
}
