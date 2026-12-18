using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 画中画窗口：游戏切到后台时，在桌面置顶显示游戏画面。
    /// 画面直接绑定主页面已有的预览帧（ScreenSource），不额外截图。
    /// 置顶 + 不激活 + 不进任务栏/Alt+Tab：弹出、显示期间都不会抢走用户的焦点。
    /// </summary>
    public partial class PipWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;

        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        /// <summary>窗口逻辑尺寸（DIP，16:9）与到屏幕边缘的留白。</summary>
        private const double PipWidthDip = 480;
        private const double PipHeightDip = 270;
        private const double PipMarginDip = 16;

        // 记住最近一次的摆放参数：窗口句柄创建后（首次 SourceInitialized）再摆一次
        private int _corner = 1;
        private IntPtr _anchorHwnd = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int newLong);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        public PipWindow()
        {
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST);
            // 句柄刚创建：按目标显示器的 DPI 重新摆到角落（构造时的 Left/Top 只是占位）
            ApplyPlacement(hwnd);
        }

        /// <summary>
        /// 摆放到指定角落。corner：0=左下 1=右下 2=左上 3=右上。
        /// 放在哪块屏幕：游戏窗口所在的显示器；游戏最小化时改用鼠标所在的显示器。
        /// </summary>
        public void PlaceAtCorner(int corner, IntPtr gameHwnd)
        {
            _corner = corner;
            _anchorHwnd = gameHwnd;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) ApplyPlacement(hwnd);
        }

        private void ApplyPlacement(IntPtr hwnd)
        {
            IntPtr monitor = IntPtr.Zero;
            if (_anchorHwnd != IntPtr.Zero && !IsIconic(_anchorHwnd))
                monitor = MonitorFromWindow(_anchorHwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero && GetCursorPos(out POINT cursor))
                monitor = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return;

            // 目标显示器的缩放：按它的 DPI 把逻辑尺寸换成设备像素。
            // 这样窗口移过去触发 DPI 变化时，WPF 建议的新尺寸与当前一致，窗口不会在角落里跳动。
            double scale = GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0
                ? dpiX / 96.0
                : 1.0;
            int width = (int)Math.Round(PipWidthDip * scale);
            int height = (int)Math.Round(PipHeightDip * scale);
            int margin = (int)Math.Round(PipMarginDip * scale);

            RECT work = mi.rcWork;
            bool left = (_corner & 1) == 0;   // 0/2 = 左侧，1/3 = 右侧
            int x = left ? work.Left + margin : work.Right - width - margin;
            int y = _corner < 2 ? work.Bottom - height - margin : work.Top + margin;

            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, x, y, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }
}
