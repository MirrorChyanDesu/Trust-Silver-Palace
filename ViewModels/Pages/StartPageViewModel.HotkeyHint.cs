using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustSP.Helpers;
using TrustSP.Services.Implementations;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>
    /// 快捷键遮罩提示：内容来自 HotkeyCoordinatorService 的快捷键树。
    /// 位置与显隐由 StartPageViewModel.Capture 的遮罩定时器驱动（跟随日志遮罩）。
    /// </summary>
    public partial class StartPageViewModel
    {
        private readonly HotkeyCoordinatorService _hotkeyCoordinator;
        private bool _hotkeyHintPrimed;   // 启动时的首次生成不打日志

        /// <summary>「快捷键遮罩提示」下拉框：0=启用 1=禁用。配置在首页「日志设置」里。</summary>
        [ObservableProperty] private int _hotkeyHintMaskIndex = 1;

        /// <summary>「快捷键提示数量」：提示遮罩可视区显示的行数，超过后循环滚动。</summary>
        [ObservableProperty] private int _hotkeyHintRowCount = Views.Windows.HotkeyHintWindow.DefaultVisibleRows;

        /// <summary>「滚动速度」：像素/秒，有上下限，避免太快看不清。</summary>
        [ObservableProperty] private int _hotkeyHintScrollSpeed = Views.Windows.HotkeyHintWindow.DefaultScrollSpeed;

        partial void OnHotkeyHintMaskIndexChanged(int value)
        {
            // 配置值与控件默认值相同时不会进这里，所以初始化后统一在 InitializeHotkeyHint 里同步一次
            if (_isInitializing) return;
            ApplyHotkeyHintSettings(log: true);
        }

        partial void OnHotkeyHintRowCountChanged(int value)
        {
            if (_isInitializing) return;
            ApplyHotkeyHintSettings(log: true);
        }

        partial void OnHotkeyHintScrollSpeedChanged(int value)
        {
            if (_isInitializing) return;
            ApplyHotkeyHintSettings(log: true);
        }

        /// <summary>
        /// 把界面上的开关、行数与速度写进配置并应用到提示遮罩。
        /// 改的是全局同一份配置，日志遮罩的定时器下一次刷新就能读到，不需要重启程序。
        /// </summary>
        private void ApplyHotkeyHintSettings(bool log)
        {
            int rows = Views.Windows.HotkeyHintWindow.ClampRows(HotkeyHintRowCount);
            if (rows != HotkeyHintRowCount) { HotkeyHintRowCount = rows; return; }   // 回调会再进来一次
            int speed = Views.Windows.HotkeyHintWindow.ClampSpeed(HotkeyHintScrollSpeed);
            if (speed != HotkeyHintScrollSpeed) { HotkeyHintScrollSpeed = speed; return; }

            _config.HotkeyHintMaskEnabled = HotkeyHintMaskIndex == 0;
            _config.HotkeyHintRowCount = rows;
            _config.HotkeyHintScrollSpeed = speed;
            if (!_isInitializing) SaveCurrentConfig();
            _windowService.SetHotkeyHintVisibleRows(rows);
            _windowService.SetHotkeyHintScrollSpeed(speed);
            if (log && _hotkeyHintPrimed)
            {
                _logService.Log($"[快捷键] 遮罩提示已{(HotkeyHintMaskIndex == 0 ? "启用" : "禁用")}，显示 {rows} 行，速度 {speed} 像素/秒");
            }
        }

        private void InitializeHotkeyHint()
        {
            // 改键 / 抢占 / 导入 / 重置后立即重生成内容，不需要重启程序
            _hotkeyCoordinator.HotKeysChanged += RefreshHotkeyHintEntries;
            // 切换界面语言后功能名要跟着变
            TranslationService.Instance.PropertyChanged += OnLanguageChangedForHotkeyHint;
            ApplyHotkeyHintSettings(log: false);
            RefreshHotkeyHintEntries();
            _hotkeyHintPrimed = true;
        }

        private void OnLanguageChangedForHotkeyHint(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TranslationService.RefreshTrigger))
                RefreshHotkeyHintEntries();
        }

        /// <summary>
        /// 按当前快捷键树重新生成提示内容并推给遮罩。
        /// 遮罩开着时下一次位置刷新（100ms 内）就按新内容显示；没开时由 WindowService 先记住，等打开时再用。
        /// </summary>
        private void RefreshHotkeyHintEntries()
        {
            var entries = HotkeyCoordinatorService.BuildHintEntries(_hotkeyCoordinator.HotKeys);
            _windowService.SetHotkeyHintEntries(entries);
            if (_hotkeyHintPrimed)
                _logService.Log($"[快捷键] 遮罩提示已更新：{entries.Count} 项");
        }

        private void DisposeHotkeyHint()
        {
            _hotkeyCoordinator.HotKeysChanged -= RefreshHotkeyHintEntries;
            TranslationService.Instance.PropertyChanged -= OnLanguageChangedForHotkeyHint;
        }
    }
}
