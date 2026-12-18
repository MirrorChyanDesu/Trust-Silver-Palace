using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
// 本项目 GlobalUsings 全局引入了 System.Windows.Forms / System.Drawing:
// 裸写 Size 会撞名(CS0104),与 DevToolsWindow.xaml.cs 同样的处理方式。
using Size = System.Windows.Size;

namespace TrustSP.Views
{
    /// <summary>
    /// 悬浮放大镜窗:默认点击穿透(不吃点击、不抢焦点),由 MagnifierService 统一控制。
    /// 定位/跟随宿主窗口、Ctrl+拖动脱钩、穿透切换全部在 MagnifierService 里全局轮询处理
    /// (本窗 Focusable=false/ShowActivated=false+穿透,自身收不到键盘/鼠标事件)。
    /// </summary>
    public partial class MagnifierWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        /// <summary>首次出现时的定位回调(入参=窗体实际尺寸,返回=左上角屏幕坐标)。</summary>
        public Func<Size, Point>? Positioner { get; set; }

        private bool _positioned;

        public MagnifierWindow()
        {
            InitializeComponent();
            Left = -10000; Top = -10000;   // 先移出屏幕,首次内容就绪后再定位,避免左上角闪一下
            ShowActivated = false;         // 不抢焦点,避免把编辑器/主窗变成非活动窗口
            SourceInitialized += (_, _) => ApplyExStyles(true);
            Loaded += (_, _) => ApplyDefaultPosition();
        }

        /// <summary>显示态:穿透(由 MagnifierService 的全局轮询在 Ctrl 按下时临时关闭)。</summary>
        public void SetHitThrough(bool hitThrough) => ApplyExStyles(hitThrough);

        private void ApplyExStyles(bool clickThrough)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            int target = clickThrough
                ? (ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)
                : ((ex & ~WS_EX_TRANSPARENT) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            if (target != ex) SetWindowLong(hwnd, GWL_EXSTYLE, target);
        }

        private void ApplyDefaultPosition()
        {
            if (_positioned || ActualWidth <= 0 || ActualHeight <= 0) return;
            var size = new Size(ActualWidth, ActualHeight);
            var p = Positioner?.Invoke(size) ?? new Point(8, 8);
            Left = p.X; Top = p.Y;
            _positioned = true;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
