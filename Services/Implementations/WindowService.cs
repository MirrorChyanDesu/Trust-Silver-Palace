using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using TrustSP.ViewModels;
using TrustSP.ViewModels.Windows;
using TrustSP.Views;
using TrustSP.Views.Windows;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    public class WindowService : IWindowService
    {
        private readonly IClipboardService _clipboardService;

        private Window? _logWindow;
        private PreviewWindow? _previewWindow;
        private PipWindow? _pipWindow;
        private OverlayWindow? _overlayWindow;
        private IEnumerable<TrustSP.Views.Controls.LogEntryLevel>? _maskAllowedLevels; // 遮罩级别过滤缓存（窗口未建时先记住）
        private AutoMusicDebugWindow? _autoMusicDebugWindow;
        private MapMatchDebugWindow? _mapMatchDebugWindow;
        private MinimapPreviewWindow? _minimapPreviewWindow;
        private AutoFishingPreviewWindow? _autoFishingPreviewWindow;

        public WindowService(IClipboardService clipboardService)
        {
            _clipboardService = clipboardService;
        }

        /// <summary>
        /// 辅助方法：把主界面强行拉到前台
        /// </summary>
        private void RestoreMainWindowFocus()
        {
            var mainWin = Application.Current?.MainWindow;
            // 应用退出时主窗口已 Close，但 Application.Current.MainWindow 仍返回该实例（WPF 不自动置空）。
            // 此时子窗口的 Closed 回调走到这里，再 Show/Activate 就会抛 InvalidOperationException。
            // Close 后 IsLoaded=false；Hide 到托盘的窗口 IsLoaded 仍 true，可正常 Show() 恢复。
            if (mainWin == null || !mainWin.IsLoaded) return;
            try
            {
                if (mainWin.WindowState == WindowState.Minimized)
                    mainWin.WindowState = WindowState.Normal;

                mainWin.Show();

                // 专治全屏游戏抢焦点
                bool wasTopmost = mainWin.Topmost;
                mainWin.Topmost = true;
                mainWin.Topmost = wasTopmost;
                mainWin.Activate();
                mainWin.Focus();
            }
            catch (InvalidOperationException)
            {
                // 恢复焦点只是辅助行为；窗口恰好在此刻被关闭时直接忽略，不让应用崩在这里
            }
        }

        public void SendLogToWindows(string message)
        {
            if (_logWindow is LogWindow lw) lw.ReceiveLog(message);
            _overlayWindow?.EnqueueLine(message);
        }

        public void ShowLogWindow(ObservableCollection<string> logs, Action onClosed)
        {
            if (_logWindow == null)
            {
                var viewModel = new LogWindowViewModel(_clipboardService, logs);

                _logWindow = new LogWindow(viewModel) { Owner = Application.Current.MainWindow };
                _logWindow.Closed += (s, e) => { _logWindow = null; onClosed?.Invoke(); };
                _logWindow.Show();
            }
        }


        public void CloseLogWindow()
        {
            _logWindow?.Close();
            _logWindow = null;
            RestoreMainWindowFocus();
        }

        public bool? ShowPromptDialog(PromptDialogViewModel viewModel)
        {
            var dialog = new PromptDialog(viewModel) { Owner = Application.Current.MainWindow };
            return dialog.ShowDialog();
        }


        public bool? ShowUpdateWindow(CheckUpdateWindowViewModel viewModel)
        {
            var dialog = new CheckUpdateWindow(viewModel);
            if (Application.Current?.MainWindow is { IsVisible: true } owner)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dialog.ShowInTaskbar = true;
            }
            return dialog.ShowDialog();
        }

        public void ShowPreviewWindow(object dataContext, Action onClosed)
        {
            if (_previewWindow == null)
            {
                _previewWindow = new PreviewWindow { DataContext = dataContext, Owner = Application.Current.MainWindow };
                _previewWindow.Closed += (s, e) => { _previewWindow = null; onClosed?.Invoke(); };
                _previewWindow.Show();
            }
        }

        public void ClosePreviewWindow()
        {
            _previewWindow?.Close();
            _previewWindow = null;
        }

        /// <summary>
        /// 显示画中画窗口（游戏切到后台时调用）。窗口实例复用，每次显示前按角落重新摆放。
        /// 不设 Owner：有 Owner 的窗口会随主窗口最小化而被系统一起隐藏，画中画需要始终能独立显示。
        /// </summary>
        public void ShowPipWindow(object dataContext, int corner, IntPtr gameHwnd)
        {
            if (_pipWindow == null)
            {
                _pipWindow = new PipWindow { DataContext = dataContext };
                _pipWindow.Closed += (_, _) => _pipWindow = null;
                _pipWindow.Show();
            }
            _pipWindow.PlaceAtCorner(corner, gameHwnd);
            if (!_pipWindow.IsVisible) _pipWindow.Show();
        }

        public void HidePipWindow()
        {
            if (_pipWindow is { IsVisible: true }) _pipWindow.Hide();
        }
        public void ShowAboutWindow()
        {
            var dialog = new AboutWindow();

            if (Application.Current?.MainWindow is { IsVisible: true } owner)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        public void ShowOverlayWindow(object dataContext)
        {
            // 缓存窗口可能已被 Close；对已关闭实例 Show() 会抛 InvalidOperationException。
            // 靠 Closed 事件把引用置 null 让下次自动重建（不用 IsLoaded：Show() 后 Loaded 异步触发）。
            if (_overlayWindow == null)
            {
                _overlayWindow = new OverlayWindow { DataContext = dataContext };
                _overlayWindow.Closed += (_, _) => _overlayWindow = null;
                // 应用创建前已设置的级别过滤（用户在设置页先勾选、再开遮罩的场景）
                if (_maskAllowedLevels != null)
                    _overlayWindow.SetMaskAllowedLevels(_maskAllowedLevels);
                _overlayWindow.Show();
            }
            else if (!_overlayWindow.IsVisible)
            {
                _overlayWindow.Show();   // Hide() 隐藏的窗口可重新 Show；已关闭的上面已重建
            }
        }

        public void HideOverlayWindow()
        {
            _overlayWindow?.HideMask();
            _hotkeyHintWindow?.HideHint();   // 快捷键提示跟随日志遮罩，一起隐藏
            RestoreMainWindowFocus(); //    压底
        }

        public void UpdateOverlayPosition(int x, int y, int width, int height)
        {
            _overlayWindow?.ShowMask(x, y, width, height);
        }

        public void SetOverlayOpacity(double opacity)
        {
            if (_overlayWindow != null) _overlayWindow.Opacity = opacity;
        }

        public void SetOverlayBackgroundOpacity(double opacity)
        {
            _overlayWindow?.SetBackgroundOpacity(opacity);
        }

        public void SetOverlayTextOpacity(double opacity)
        {
            _overlayWindow?.SetTextOpacity(opacity);
        }

        public void SetMaskAllowedLevels(IEnumerable<TrustSP.Views.Controls.LogEntryLevel> levels)
        {
            _maskAllowedLevels = levels;
            _overlayWindow?.SetMaskAllowedLevels(levels);
        }

        // ===== 快捷键遮罩提示 =====
        private HotkeyHintWindow? _hotkeyHintWindow;
        private IReadOnlyList<Models.HotkeyHintEntry> _hotkeyHintEntries = Array.Empty<Models.HotkeyHintEntry>();
        private double _hintBackgroundOpacity = 0.1;
        private double _hintTextOpacity = 1.0;
        private int _hintVisibleRows = HotkeyHintWindow.DefaultVisibleRows;
        private int _hintScrollSpeed = HotkeyHintWindow.DefaultScrollSpeed;

        public void SetHotkeyHintScrollSpeed(int pixelsPerSecond)
        {
            _hintScrollSpeed = HotkeyHintWindow.ClampSpeed(pixelsPerSecond);
            _hotkeyHintWindow?.SetScrollSpeed(_hintScrollSpeed);
        }

        public void SetHotkeyHintVisibleRows(int rows)
        {
            _hintVisibleRows = HotkeyHintWindow.ClampRows(rows);
            _hotkeyHintWindow?.SetVisibleRows(_hintVisibleRows);
        }

        public void SetHotkeyHintEntries(IReadOnlyList<Models.HotkeyHintEntry> entries)
        {
            _hotkeyHintEntries = entries ?? Array.Empty<Models.HotkeyHintEntry>();
            if (_hotkeyHintWindow != null)
            {
                _hotkeyHintWindow.SetEntries(_hotkeyHintEntries);
                if (_hotkeyHintEntries.Count == 0) _hotkeyHintWindow.HideHint();
            }
        }

        public void SetHotkeyHintStyle(double backgroundOpacity, double textOpacity)
        {
            _hintBackgroundOpacity = backgroundOpacity;
            _hintTextOpacity = textOpacity;
            _hotkeyHintWindow?.SetStyle(backgroundOpacity, textOpacity);
        }

        public double GetHotkeyHintHeight()
        {
            if (_hotkeyHintEntries.Count == 0) return 0;
            EnsureHotkeyHintWindow();
            return _hotkeyHintWindow.ContentHeight;
        }

        public double UpdateHotkeyHintPosition(int x, int y, int width)
        {
            if (_hotkeyHintEntries.Count == 0)
            {
                _hotkeyHintWindow?.HideHint();
                return 0;
            }
            return EnsureHotkeyHintWindow().ShowAt(x, y, width);
        }

        private HotkeyHintWindow EnsureHotkeyHintWindow()
        {
            if (_hotkeyHintWindow == null)
            {
                _hotkeyHintWindow = new HotkeyHintWindow();
                _hotkeyHintWindow.Closed += (_, _) => _hotkeyHintWindow = null;
                _hotkeyHintWindow.SetEntries(_hotkeyHintEntries);
                _hotkeyHintWindow.SetVisibleRows(_hintVisibleRows);
                _hotkeyHintWindow.SetScrollSpeed(_hintScrollSpeed);
                _hotkeyHintWindow.SetStyle(_hintBackgroundOpacity, _hintTextOpacity);
            }
            return _hotkeyHintWindow;
        }

        public void SetHotkeyHintOpacity(double opacity)
        {
            if (_hotkeyHintWindow != null) _hotkeyHintWindow.Opacity = opacity;
        }

        public void ShowAutoMusicDebugWindow(object dataContext)
        {
            if (_autoMusicDebugWindow == null || !_autoMusicDebugWindow.IsVisible)
            {
                _autoMusicDebugWindow = new AutoMusicDebugWindow
                {
                    DataContext = dataContext,
                    Owner = Application.Current.MainWindow
                };
                // 用户点右上角X关闭时，也恢复主界面
                _autoMusicDebugWindow.Closed += (s, e) => { _autoMusicDebugWindow = null; RestoreMainWindowFocus(); };
                _autoMusicDebugWindow.Show();
            }
            else
            {
                _autoMusicDebugWindow.Activate();
            }
        }

        public void ShowStartErrorWindow()
        {
            // 统一走 EngineGuard 单例弹窗，避免与自动化/快捷键路径重复弹窗
            EngineGuard.ForceShowGuide();
        }

        public void ShowMapMatchDebugWindow(MapMatchDebugWindowViewModel viewModel)
        {
            if (_mapMatchDebugWindow == null || !_mapMatchDebugWindow.IsVisible)
            {
                _mapMatchDebugWindow = new MapMatchDebugWindow
                {
                    DataContext = viewModel,
                    Owner = Application.Current.MainWindow
                };
                // 用户点右上角X关闭时，也恢复主界面
                _mapMatchDebugWindow.Closed += (s, e) => { _mapMatchDebugWindow = null; RestoreMainWindowFocus(); };
                _mapMatchDebugWindow.Show();
            }
            else
            {
                _mapMatchDebugWindow.Activate();
            }
        }

        public void CloseMapMatchDebugWindow()
        {
            _mapMatchDebugWindow?.Close();
            _mapMatchDebugWindow = null;
            RestoreMainWindowFocus(); //    压底
        }

        /// <summary>打开（或激活）小地图取值预览窗口。</summary>
        public void ShowMinimapPreviewWindow(MinimapPreviewWindowViewModel viewModel)
        {
            if (_minimapPreviewWindow == null || !_minimapPreviewWindow.IsVisible)
            {
                _minimapPreviewWindow = new MinimapPreviewWindow
                {
                    DataContext = viewModel,
                    Owner = Application.Current.MainWindow
                };
                _minimapPreviewWindow.Closed += (s, e) =>
                {
                    viewModel.IsWindowOpen = false;
                    viewModel.IsLivePreview = false;   // 关窗口即停实时跟随
                    _minimapPreviewWindow = null;
                    RestoreMainWindowFocus();
                };
                viewModel.IsWindowOpen = true;
                _minimapPreviewWindow.Show();
            }
            else
            {
                _minimapPreviewWindow.Activate();
            }
        }

        public void CloseMinimapPreviewWindow()
        {
            if (_minimapPreviewWindow?.DataContext is MinimapPreviewWindowViewModel vm)
            {
                vm.IsWindowOpen = false;
                vm.IsLivePreview = false;
            }
            _minimapPreviewWindow?.Close();
            _minimapPreviewWindow = null;
            RestoreMainWindowFocus();
        }

        public Window? ShowAutoFishingPreviewWindow(AutoFishingPreviewViewModel viewModel)
        {
            if (_autoFishingPreviewWindow == null || !_autoFishingPreviewWindow.IsVisible)
            {
                _autoFishingPreviewWindow = new AutoFishingPreviewWindow
                {
                    DataContext = viewModel,
                    Owner = Application.Current.MainWindow
                };
                // 用户点右上角X关闭时，也恢复主界面
                _autoFishingPreviewWindow.Closed += (s, e) => { _autoFishingPreviewWindow = null; RestoreMainWindowFocus(); };
                _autoFishingPreviewWindow.Show();
                return _autoFishingPreviewWindow;
            }
            else
            {
                _autoFishingPreviewWindow.Activate();
                return _autoFishingPreviewWindow;
            }
        }

        public void CloseAutoFishingPreviewWindow()
        {
            _autoFishingPreviewWindow?.Close();
            _autoFishingPreviewWindow = null;
            RestoreMainWindowFocus();
        }

        public bool ShowMirrorDisclaimerDialog() => new MirrorDisclaimerWindow().ShowDialog() == true;

        public string? ShowMirrorCdkInputDialog()
        {
            var dialog = new MirrorCdkInputDialog();
            return dialog.ShowDialog() == true ? dialog.Cdk : null;
        }

        public void ShowDocViewer(string title, string content) => new DocViewerWindow(title, content).Show();

        public void ShowDocViewerDialog(string title, string content)
        {
            var win = new DocViewerWindow(title, content);
            // 主窗口已加载时作为其子窗口，保证弹在主窗口之上；托盘静默启动等场景下没有可用主窗口则独立居中
            if (Application.Current?.MainWindow is { IsLoaded: true } owner)
            {
                win.Owner = owner;
            }
            win.ShowDialog();
        }

        public void ShowFontDownloadDialog(FontDownloadWindowViewModel viewModel, ILogService logService)
            => new FontDownloadWindow(viewModel, logService).ShowDialog();
    }
}