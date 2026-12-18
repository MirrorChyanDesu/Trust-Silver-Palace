using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace TrustSP.Views
{
    public partial class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        private bool _isClosed;   // Close 后 WPF 禁止再改 Visibility / Show；自建标志比 IsLoaded 可靠（Loaded 异步触发）

        public OverlayWindow()
        {
            InitializeComponent();
            LogConsole.MaxVisibleLines = 10;
            this.SourceInitialized += OverlayWindow_SourceInitialized;
            this.Closed += (_, _) => _isClosed = true;
        }

        private void OverlayWindow_SourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int extendedStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, extendedStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
        }

        public void EnqueueLine(string line)
        {
            // 级别过滤统一由 LogConsole 的 _maskAllowedLevels 处理（可通过 SetMaskAllowedLevels 实时调整）
            LogConsole.EnqueueLine(line);
        }

        /// <summary>设置遮罩允许显示的日志级别（纯并集）。由 StartPageViewModel 在勾选变化时调用。</summary>
        public void SetMaskAllowedLevels(IEnumerable<TrustSP.Views.Controls.LogEntryLevel> levels)
        {
            LogConsole.SetMaskAllowedLevels(levels);
        }

        public void SetBackgroundOpacity(double opacity)
        {
            byte a = (byte)(Math.Clamp(opacity, 0, 1) * 255);
            MainBorder.Background = new SolidColorBrush(Color.FromArgb(a, 0x12, 0x12, 0x12));
        }

        public void SetTextOpacity(double opacity)
        {
            LogConsole.Opacity = Math.Clamp(opacity, 0, 1);
        }

        public void ShowMask(double x, double y, double width, double height)
        {
            // 已 Close 的窗口不能改 Visibility / 调 Show()；调用方(WindowService)负责重建
            if (_isClosed) return;
            this.Left = x;
            this.Top = y;
            this.Width = width;
            this.Height = height;

            if (!this.IsVisible) this.Show();
        }

        public void HideMask()
        {
            if (_isClosed) return;
            if (this.IsVisible) this.Hide();
        }
    }
}
