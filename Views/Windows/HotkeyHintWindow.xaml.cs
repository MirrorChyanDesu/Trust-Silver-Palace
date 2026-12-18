using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using TrustSP.Helpers;
using TrustSP.Models;
// GlobalUsings.cs 全局引入了 System.Drawing，裸写 Color / Size 会撞名（CS0104）
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 快捷键遮罩提示：盖在游戏窗口上、位于日志遮罩正上方的置顶穿透小窗，列出已配置的快捷键。
    /// 可视区固定显示若干行（默认 4 行，可设置）；超过时整列向上匀速循环滚动。
    /// 位置与显隐由 StartPageViewModel 的遮罩定时器驱动（与日志遮罩同一节拍）。
    /// </summary>
    public partial class HotkeyHintWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        /// <summary>可视区默认显示的行数。</summary>
        public const int DefaultVisibleRows = 4;
        public const int MinRows = 1;
        public const int MaxRows = 20;
        private const double RowHeight = 22;           // 与 XAML 里每行的 Height 一致
        public const int DefaultScrollSpeed = 20;      // 像素/秒，约 1 秒滚过一行
        public const int MinScrollSpeed = 5;           // 最低速度：约 4.4 秒一行
        public const int MaxScrollSpeed = 40;          // 上限：再快就看不清了

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        private bool _isClosed;
        private bool _shouldRoll;
        private int _entryCount;
        private int _visibleRows = DefaultVisibleRows;
        private int _scrollSpeed = DefaultScrollSpeed;
        private readonly System.Windows.Threading.DispatcherTimer _rollTimer;
        private DateTime _lastTickUtc;
        private double _scrollOffset;

        /// <summary>把设置值限制在允许范围内。</summary>
        public static int ClampRows(int rows) => Math.Clamp(rows, MinRows, MaxRows);
        /// <summary>把滚动速度限制在允许范围内（避免太快看不清）。</summary>
        public static int ClampSpeed(int pixelsPerSecond) => Math.Clamp(pixelsPerSecond, MinScrollSpeed, MaxScrollSpeed);

        /// <summary>可视区当前显示的行数。</summary>
        public int VisibleRows => _visibleRows;

        /// <summary>可视区高度（不含标题与内边距），单位是 WPF 逻辑像素。</summary>
        public double ViewportHeight => _visibleRows * RowHeight;

        public HotkeyHintWindow()
        {
            InitializeComponent();
            UpdateTitle(0);
            // 30ms 一拍，每拍只改一次 RenderTransform 的 Y；不触发布局、不量控件、不阻塞 UI
            _rollTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _rollTimer.Tick += (_, _) => AdvanceScrollFromClock();
            this.SourceInitialized += HotkeyHintWindow_SourceInitialized;
            this.Closed += (_, _) => { _isClosed = true; _rollTimer.Stop(); };
        }

        private void HotkeyHintWindow_SourceInitialized(object? sender, EventArgs e)
        {
            // 鼠标穿透 + 不进任务栏/Alt+Tab（与日志遮罩一致）
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int extendedStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, extendedStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
        }

        /// <summary>
        /// 窗口内容实际高度（含标题与内边距），单位与 Window.Top 相同（WPF 逻辑像素）。
        /// 窗口没显示过时 ActualHeight 恒为 0，所以先按当前宽度手动量一次。
        /// </summary>
        public double ContentHeight
        {
            get
            {
                if (_isClosed || MainBorder == null) return 0;
                if (this.IsVisible)
                {
                    UpdateLayout();
                    if (MainBorder.ActualHeight > 0) return MainBorder.ActualHeight;
                }
                double width = double.IsNaN(this.Width) ? 450 : this.Width;
                MainBorder.Measure(new Size(width, double.PositiveInfinity));
                return MainBorder.DesiredSize.Height;
            }
        }

        /// <summary>循环滚动是否正在运行（条数超过可视行数且窗口已显示）。</summary>
        public bool IsRolling => _rollTimer.IsEnabled;

        /// <summary>设置可视区显示的行数（超出范围会自动收拢）；条数超过它才会滚动。立即生效，不需要重建窗口。</summary>
        public void SetVisibleRows(int rows)
        {
            _visibleRows = ClampRows(rows);
            Viewport.Height = ViewportHeight;
            ApplyRollMode();
            RestartRolling();
        }

        /// <summary>设置滚动速度（像素/秒），立即生效，不需要重启或重开遮罩。</summary>
        public void SetScrollSpeed(int pixelsPerSecond) => _scrollSpeed = ClampSpeed(pixelsPerSecond);

        public void SetEntries(IReadOnlyList<HotkeyHintEntry> entries)
        {
            // 两份相同的内容首尾相接：可视区里永远有下一行可以接上
            HintList.ItemsSource = entries;
            HintListRepeat.ItemsSource = entries;
            _entryCount = entries.Count;
            ApplyRollMode();
            UpdateTitle(entries.Count);
            RestartRolling();
        }

        /// <summary>按「条数是否超过可视行数」决定要不要滚动、副本列表要不要显示。</summary>
        private void ApplyRollMode()
        {
            _shouldRoll = _entryCount > _visibleRows;
            HintListRepeat.Visibility = _shouldRoll ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateTitle(int count)
        {
            // 💡 单独成一段并指定彩色表情字体：跟在普通字体后面时系统可能挑到单色的符号字体，灯就变成了黑白轮廓
            string title = TranslationService.Instance["已配置的快捷键"] + (count > 0 ? $"（{count}）" : "");
            TitleText.Inlines.Clear();
            TitleText.Inlines.Add(new System.Windows.Documents.Run("💡 ") { FontFamily = new System.Windows.Media.FontFamily("Segoe UI Emoji"), FontWeight = FontWeights.Normal });
            TitleText.Inlines.Add(new System.Windows.Documents.Run(title));
        }

        public void SetStyle(double backgroundOpacity, double textOpacity)
        {
            byte a = (byte)(Math.Clamp(backgroundOpacity, 0, 1) * 255);
            MainBorder.Background = new SolidColorBrush(Color.FromArgb(a, 0x12, 0x12, 0x12));
            // 只调文字与列表，不动边框
            Roll.Opacity = Math.Clamp(textOpacity, 0, 1);
        }

        /// <summary>摆到指定位置并显示（已在显示则只移动）。返回内容实际高度。</summary>
        public double ShowAt(double x, double y, double width)
        {
            if (_isClosed || MainBorder == null) return 0;
            this.Left = x;
            this.Top = y;
            this.Width = width;

            if (!this.IsVisible)
            {
                this.Show();
                UpdateLayout();
                RestartRolling();   // 没显示过时量不到高度，滚动要等真正显示后再启动
            }
            return ContentHeight;
        }

        public void HideHint()
        {
            if (_isClosed) return;
            StopRolling();
            if (this.IsVisible) this.Hide();
        }

        /// <summary>
        /// 启动循环滚动：只用「条数 × 行高」这个固定值算一圈的长度，不读任何控件的 ActualHeight。
        /// 之前的写法依赖动画和排版高度，窗口刚显示时高度量不到 / 动画被重置，滚动就会整个消失。
        /// </summary>
        private void RestartRolling()
        {
            StopRolling();
            if (!_shouldRoll || !this.IsVisible) return;
            _lastTickUtc = DateTime.UtcNow;
            _rollTimer.Start();
            RollShift.Y = -_scrollOffset;
        }

        /// <summary>定时器一拍：按真实经过时间算出该滚多少，到一圈末尾取模回到起点（首尾无缝）。</summary>
        private void AdvanceScrollFromClock()
        {
            if (!this.IsVisible) { StopRolling(); return; }
            var now = DateTime.UtcNow;
            AdvanceScroll(now - _lastTickUtc);
            _lastTickUtc = now;
        }

        /// <summary>推进滚动（公开便于测试）：只改 RenderTransform.Y，不触发布局。</summary>
        public void AdvanceScroll(TimeSpan elapsed)
        {
            double onePass = _entryCount * RowHeight;   // 一份列表的完整高度
            if (onePass <= 0 || !_shouldRoll) return;
            _scrollOffset = (_scrollOffset + elapsed.TotalSeconds * _scrollSpeed) % onePass;
            RollShift.Y = -_scrollOffset;
        }

        private void StopRolling()
        {
            _rollTimer.Stop();
            _scrollOffset = 0;
            RollShift.Y = 0;
        }
    }
}
