using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using TrustSP.ViewModels;
using TrustSP.ViewModels.Windows;

namespace TrustSP.Services.Interfaces
{
    public interface IWindowService
    {
        void ShowLogWindow(ObservableCollection<string> logs, Action onClosed);
        void CloseLogWindow();
        void SendLogToWindows(string message);
        bool? ShowPromptDialog(PromptDialogViewModel viewModel);
        bool? ShowUpdateWindow(CheckUpdateWindowViewModel viewModel);
        void ShowPreviewWindow(object dataContext, Action onClosed);
        void ClosePreviewWindow();
        void ShowPipWindow(object dataContext, int corner, IntPtr gameHwnd);
        void HidePipWindow();
        void ShowOverlayWindow(object dataContext);
        void HideOverlayWindow();
        void UpdateOverlayPosition(int x, int y, int width, int height);
        void SetOverlayOpacity(double opacity);
        void SetOverlayBackgroundOpacity(double opacity);
        void SetOverlayTextOpacity(double opacity);
        void SetMaskAllowedLevels(IEnumerable<TrustSP.Views.Controls.LogEntryLevel> levels);

        // ===== 快捷键遮罩提示（跟随日志遮罩：位于其正上方，日志遮罩隐藏时一并隐藏） =====
        /// <summary>设置提示内容。为空时提示遮罩不再显示。</summary>
        void SetHotkeyHintEntries(IReadOnlyList<TrustSP.Models.HotkeyHintEntry> entries);
        /// <summary>设置提示遮罩的背景 / 文字透明度（与日志遮罩同一套数值）。</summary>
        void SetHotkeyHintStyle(double backgroundOpacity, double textOpacity);
        /// <summary>设置提示遮罩可视区显示的行数（超过后循环滚动）。提示窗口没创建时先记住，创建时再用。</summary>
        void SetHotkeyHintVisibleRows(int rows);
        /// <summary>设置提示遮罩的滚动速度（像素/秒）。提示窗口没创建时先记住，创建时再用。</summary>
        void SetHotkeyHintScrollSpeed(int pixelsPerSecond);
        /// <summary>提示遮罩内容实际高度（没有已配置的快捷键时为 0）。只测量，不显示、不移动。</summary>
        double GetHotkeyHintHeight();
        /// <summary>把提示遮罩摆到指定位置（其左上角）并显示（未创建则创建；内容为空则隐藏并返回 0）。返回其内容实际高度。</summary>
        double UpdateHotkeyHintPosition(int x, int y, int width);
        /// <summary>设置提示遮罩整体透明度（游戏在前台为 1，否则为 0）。</summary>
        void SetHotkeyHintOpacity(double opacity);
        void ShowAutoMusicDebugWindow(object dataContext);
        void ShowAboutWindow();

        void ShowStartErrorWindow();
        void ShowMapMatchDebugWindow(MapMatchDebugWindowViewModel viewModel);
        void CloseMapMatchDebugWindow();
        void ShowMinimapPreviewWindow(MinimapPreviewWindowViewModel viewModel);
        void CloseMinimapPreviewWindow();

        Window? ShowAutoFishingPreviewWindow(AutoFishingPreviewViewModel viewModel);
        void CloseAutoFishingPreviewWindow();
    }
}