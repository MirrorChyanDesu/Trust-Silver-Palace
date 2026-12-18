using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using TrustSP.ViewModels.Dps;

namespace TrustSP.Views.Windows
{
    public partial class DpsAnalyzerWindow : Window
    {
        // ===== Win32：WS_EX_TRANSPARENT = 该窗口对鼠标完全透明（钉住模式）=====
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;

        // ===== Win32：WM_NCHITTEST 边缘拖拽（WindowStyle=None 补回缩放边框）=====
        private const int WM_NCHITTEST = 0x0084;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;
        private const int ResizeBorderThickness = 6;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        private DispatcherTimer? _pinTimer;
        private bool _isPinned;
        private bool _clickThroughOn;
        private bool _isDragging;

        public DpsAnalyzerWindow()
        {
            InitializeComponent();
            Closed += (_, _) => StopPinMode();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = (HwndSource?)HwndSource.FromVisual(this);
            source?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCHITTEST)
            {
                var screenX = (short)(lParam.ToInt64() & 0xFFFF);
                var screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var pos = PointFromScreen(new System.Windows.Point(screenX, screenY));

                if (pos.X >= 0 && pos.X <= ActualWidth && pos.Y >= 0 && pos.Y <= ActualHeight)
                {
                    var left = pos.X <= ResizeBorderThickness;
                    var right = pos.X >= ActualWidth - ResizeBorderThickness;
                    var top = pos.Y <= ResizeBorderThickness;
                    var bottom = pos.Y >= ActualHeight - ResizeBorderThickness;

                    if (top && left) { handled = true; return (IntPtr)HTTOPLEFT; }
                    if (top && right) { handled = true; return (IntPtr)HTTOPRIGHT; }
                    if (bottom && left) { handled = true; return (IntPtr)HTBOTTOMLEFT; }
                    if (bottom && right) { handled = true; return (IntPtr)HTBOTTOMRIGHT; }
                    if (left) { handled = true; return (IntPtr)HTLEFT; }
                    if (right) { handled = true; return (IntPtr)HTRIGHT; }
                    if (top) { handled = true; return (IntPtr)HTTOP; }
                    if (bottom) { handled = true; return (IntPtr)HTBOTTOM; }
                }
            }
            return IntPtr.Zero;
        }

        private void OnTitlebarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                _isDragging = true;
                try
                {
                    DragMove();
                }
                finally
                {
                    _isDragging = false;
                }
            }
        }

        /// <summary>↻ 清空当前战斗数据。</summary>
        private void OnClearClick(object sender, RoutedEventArgs e)
        {
            var dashboard = DataContext?.GetType()
                .GetProperty("Dashboard")?.GetValue(DataContext) as DpsDashboardViewModel;
            dashboard?.ClearData();
        }

        /// <summary>
        /// 📌 钉住：窗口置顶 + 除标题栏外全部鼠标穿透。
        /// 同一个系统图钉字形 E718：未钉住 = 斜 45°，钉住 = 旋转 -45° 变竖直。
        /// </summary>
        private void OnPinClick(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;
            PinRotate.Angle = _isPinned ? -45 : 0;
            PinButton.ToolTip = _isPinned ? "取消钉住" : "钉住（置顶 + 内容区鼠标穿透）";

            if (_isPinned)
            {
                Topmost = true;
                StartPinTimer();
            }
            else
            {
                Topmost = false;
                StopPinMode();
            }
        }

        private void StartPinTimer()
        {
            if (_pinTimer == null)
            {
                _pinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _pinTimer.Tick += (_, _) => UpdateClickThrough();
            }
            _pinTimer.Start();
        }

        private void StopPinMode()
        {
            _pinTimer?.Stop();
            SetClickThrough(false);
        }

        private void UpdateClickThrough()
        {
            if (!_isPinned || _isDragging) return;

            GetCursorPos(out var cursor);
            var topLeft = TitleBar.PointToScreen(new System.Windows.Point(0, 0));
            var inTitleBar =
                cursor.X >= topLeft.X && cursor.X <= topLeft.X + TitleBar.ActualWidth &&
                cursor.Y >= topLeft.Y && cursor.Y <= topLeft.Y + TitleBar.ActualHeight;

            SetClickThrough(!inTitleBar);
        }

        private void SetClickThrough(bool enable)
        {
            if (enable == _clickThroughOn) return;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var style = GetWindowLong(hwnd, GWL_EXSTYLE);
            style = enable ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
            SetWindowLong(hwnd, GWL_EXSTYLE, style);
            _clickThroughOn = enable;
        }

        private void OnMinimizeClick(object sender, RoutedEventArgs e)
            => WindowState = WindowState.Minimized;

        private void OnCloseClick(object sender, RoutedEventArgs e)
            => Close();
    }
}
