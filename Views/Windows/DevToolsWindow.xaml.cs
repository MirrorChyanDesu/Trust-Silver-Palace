using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrustSP.ViewModels;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WPoint = System.Windows.Point;

namespace TrustSP.Views
{
    public partial class DevToolsWindow : Wpf.Ui.Controls.FluentWindow
    {
        private DevToolsWindowViewModel? Vm => DataContext as DevToolsWindowViewModel;
        private WPoint? _selStart;   // 框选起点(相对 FrameImageCtl)

        // ============ 画面缩放/平移 ============
        private const double MinZoom = 0.5;
        private const double MaxZoom = 8.0;
        private double _zoom = 1.0;        // 相对"适应窗口"的倍率
        private double _fitScale = 1.0;    // 1.0 倍时画面像素→显示像素的比例
        private bool _applyingZoom;        // 防止 SizeChanged → FitImage → ApplyZoom 递归

        private bool _panning;             // 中键拖动平移中
        private WPoint _panStart;
        private double _panStartH, _panStartV;

        // VM 是 DI 单例、窗口每次打开都 new:必须成对订阅/取消订阅,否则开窗 N 次就泄漏 2N 个委托,
        // 每次 FrameImage 变化都会跑 2N 遍缩放/重排("越用越卡"的根因)。
        private System.ComponentModel.PropertyChangedEventHandler? _vmHandler;
        private DevToolsWindowViewModel? _hookedVm;

        public DevToolsWindow()
        {
            InitializeComponent();
            this.Activated += (_, _) => { Vm?.OnWindowActivated(); FitImage(); };
            this.Loaded += (_, _) => { FitImage(); Vm?.OnWindowOpened(); };   // 打开才允许抓帧
            this.Closed += (_, _) => { UnhookVm(); Vm?.OnWindowClosed(); };
            this.DataContextChanged += (_, _) => HookFrameImage();
        }

        // ============ 让 Image/Canvas 精确等于画面显示尺寸(黑边在控件外) ============
        private int _lastFitW, _lastFitH;   // 上次布局用的源图尺寸:实时预览每帧都换 FrameImage,但尺寸不变时无需重排

        /// <summary>幂等订阅:先取消旧订阅再挂新订阅,避免 DataContextChanged 重复挂导致委托叠加。</summary>
        private void HookFrameImage()
        {
            UnhookVm();
            var vm = Vm;
            if (vm == null) return;

            _vmHandler = (_, e) =>
            {
                if (e.PropertyName == nameof(DevToolsWindowViewModel.FrameImage))
                {
                    ApplyScalingMode();
                    var bs = Vm?.FrameImage;
                    if (bs != null && (bs.PixelWidth != _lastFitW || bs.PixelHeight != _lastFitH))
                        Dispatcher.BeginInvoke(new Action(FitImage),
                            System.Windows.Threading.DispatcherPriority.Loaded);
                }
                else if (e.PropertyName == nameof(DevToolsWindowViewModel.IsFrozen))
                {
                    ApplyScalingMode();
                }
            };
            vm.PropertyChanged += _vmHandler;
            _hookedVm = vm;
            ApplyScalingMode();
            Dispatcher.BeginInvoke(new Action(FitImage),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void UnhookVm()
        {
            if (_hookedVm != null && _vmHandler != null)
                _hookedVm.PropertyChanged -= _vmHandler;
            _hookedVm = null;
            _vmHandler = null;
        }

        /// <summary>实时预览(20fps)用 Linear 低开销缩放;冻结检查时才切 HighQuality(Fant) 保证清晰度。
        /// 高质量模式对 1920×1080 每帧重采样会把渲染线程打满,是预览卡死的帮凶之一。</summary>
        private void ApplyScalingMode()
        {
            RenderOptions.SetBitmapScalingMode(FrameImageCtl,
                Vm is { IsFrozen: true }
                    ? System.Windows.Media.BitmapScalingMode.HighQuality
                    : System.Windows.Media.BitmapScalingMode.Linear);
        }

        private void FrameHost_SizeChanged(object sender, SizeChangedEventArgs e)
        { if (!_applyingZoom) FitImage(); }

        /// <summary>重算"适应窗口"基准比例。必须用 ScrollViewer 外框尺寸：
        /// 放大后 FrameHost 会被内容撑大、滚动条出现会让 ViewportWidth 变小，
        /// 若拿这两个值当基准会形成正反馈/震荡。ActualWidth 恒定，缩放过程不受影响。</summary>
        private void FitImage()
        {
            var bs = Vm?.FrameImage;
            if (bs == null || bs.PixelWidth < 1 || bs.PixelHeight < 1) return;
            double vw = FrameScroll.ActualWidth, vh = FrameScroll.ActualHeight;
            if (vw < 1 || vh < 1) { vw = FrameScroll.ViewportWidth; vh = FrameScroll.ViewportHeight; }
            if (vw < 1 || vh < 1) return;
            double fit = Math.Min(vw / bs.PixelWidth, vh / bs.PixelHeight);
            if (fit <= 0) return;
            _fitScale = fit;
            _lastFitW = bs.PixelWidth; _lastFitH = bs.PixelHeight;
            ApplyZoom();
        }

        /// <summary>把当前倍率落成 Image/Canvas 的实际宽高。
        /// 不改 RenderTransform，所以 GetPosition(FrameImageCtl) 拿到的始终是真实显示坐标，
        /// ToImage 的"一步除法"在任意倍率下都精确。</summary>
        private void ApplyZoom()
        {
            var bs = Vm?.FrameImage;
            if (bs == null || _fitScale <= 0 || _applyingZoom) return;
            _applyingZoom = true;
            try
            {
                double w = Math.Max(1, Math.Floor(bs.PixelWidth * _fitScale * _zoom));
                double h = Math.Max(1, Math.Floor(bs.PixelHeight * _fitScale * _zoom));
                FrameImageCtl.Width = w; FrameImageCtl.Height = h;   // 控件=画面,Stretch=Fill 无变形
                CrossCanvas.Width = w; CrossCanvas.Height = h;       // 覆盖层与画面逐像素对齐

                // 容器至少铺满视口：让 ScrollViewer 从第一档放大起就存在可滚动范围，
                // 锚点校正立刻生效；否则内容小于视口时 offset 恒为 0、只能居中，
                // 会在"刚好超出视口"那一档突然跳一下，看起来就是失去焦点。
                ImageHost.Width = Math.Max(w, FrameScroll.ActualWidth);
                ImageHost.Height = Math.Max(h, FrameScroll.ActualHeight);

                if (ZoomLabel != null) ZoomLabel.Text = $"{_zoom * 100:0}%";
            }
            finally { _applyingZoom = false; }
        }

        // ============ 滚轮缩放：以十字(鼠标)指向的那个像素为锚点，全程不跑掉 ============
        private void FrameScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var bs = Vm?.FrameImage;
            if (bs == null) return;
            e.Handled = true;   // 阻止 ScrollViewer 自带按行滚动

            double sBefore = ImgScale();
            if (sBefore <= 0) return;

            // 锚点参考系取 ScrollViewer 控件本身：鼠标物理位置不动时，这个坐标
            // 不随内容缩放/滚动而变，比"缩放前后相对 Image 求差量"可靠得多。
            var anchorViewport = e.GetPosition(FrameScroll);
            var originBefore = FrameImageCtl.TransformToVisual(FrameScroll).Transform(new WPoint(0, 0));

            // 十字当前指向的源图像像素 —— 整个缩放过程要保持不变的量。
            // clamp 是为了鼠标落在黑边时锚点取最近边缘像素，不至于把画面拽飞。
            double px = Math.Clamp((anchorViewport.X - originBefore.X) / sBefore, 0, bs.PixelWidth - 1);
            double py = Math.Clamp((anchorViewport.Y - originBefore.Y) / sBefore, 0, bs.PixelHeight - 1);

            double newZoom = e.Delta > 0
                ? Math.Min(MaxZoom, _zoom * 1.2)
                : Math.Max(MinZoom, _zoom / 1.2);
            if (Math.Abs(newZoom - _zoom) < 1e-9) return;

            _zoom = newZoom;
            ApplyZoom();
            FrameScroll.UpdateLayout();

            double sAfter = ImgScale();
            if (sAfter <= 0) return;
            // TransformToVisual 已包含当前滚动偏移，所以直接在现有 offset 上叠加差量：
            // 让 px/py 那个像素重新落回 anchorViewport(十字)下面。
            var originAfter = FrameImageCtl.TransformToVisual(FrameScroll).Transform(new WPoint(0, 0));
            FrameScroll.ScrollToHorizontalOffset(
                FrameScroll.HorizontalOffset + originAfter.X + px * sAfter - anchorViewport.X);
            FrameScroll.ScrollToVerticalOffset(
                FrameScroll.VerticalOffset + originAfter.Y + py * sAfter - anchorViewport.Y);
            FrameScroll.UpdateLayout();

            // 滚轮时鼠标没动，WPF 不会再发 MouseMove，十字线会停在旧位置 —— 这正是"失焦"观感。
            // 主动按新布局重绘十字并刷新放大镜，让它继续钉在同一个源像素上。
            SyncCrosshair(anchorViewport);
        }

        /// <summary>按当前布局把十字线/放大镜重新对齐到指定的视口坐标(通常是鼠标位置)。</summary>
        private void SyncCrosshair(WPoint anchorViewport)
        {
            if (Vm?.FrameImage == null) return;
            var origin = FrameImageCtl.TransformToVisual(FrameScroll).Transform(new WPoint(0, 0));
            var at = new WPoint(anchorViewport.X - origin.X, anchorViewport.Y - origin.Y);
            DrawCrosshairAt(at);
            var (px, py, ok) = ToImage(at);
            if (ok) Vm.OnFrameMouseMove(px, py);
        }

        private void DrawCrosshairAt(WPoint p)
        {
            CrossV.Visibility = CrossH.Visibility = Visibility.Visible;
            CrossV.X1 = p.X; CrossV.X2 = p.X; CrossV.Y1 = 0; CrossV.Y2 = CrossCanvas.ActualHeight;
            CrossH.Y1 = p.Y; CrossH.Y2 = p.Y; CrossH.X1 = 0; CrossH.X2 = CrossCanvas.ActualWidth;
        }

        private void OnZoomFitClick(object sender, RoutedEventArgs e) => ResetZoom();

        private void OpenDoc_Click(object sender, RoutedEventArgs e) => TrustSP.Views.Windows.DocViewerWindow.ShowDoc("开发者工具", "UsageGuide_DeveloperTools.md");

        private void ResetZoom()
        {
            _zoom = 1.0;
            FitImage();
            FrameScroll.ScrollToHorizontalOffset(0);
            FrameScroll.ScrollToVerticalOffset(0);
            FrameScroll.UpdateLayout();
            if (ZoomLabel != null) ZoomLabel.Text = "100%";
            // 复原同样会改变布局，若鼠标仍在画面上(双击中键场景)，把十字重新对齐
            if (FrameScroll.IsMouseOver)
                SyncCrosshair(System.Windows.Input.Mouse.GetPosition(FrameScroll));
        }

        // ============ 中键拖动平移 / 双击中键复原 ============
        private void FrameScroll_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || Vm?.FrameImage == null) return;
            if (e.ClickCount >= 2) { ResetZoom(); e.Handled = true; return; }

            _panning = true;
            _panStart = e.GetPosition(FrameScroll);
            _panStartH = FrameScroll.HorizontalOffset;
            _panStartV = FrameScroll.VerticalOffset;
            FrameScroll.CaptureMouse();
            FrameHost.Cursor = System.Windows.Input.Cursors.ScrollAll;
            e.Handled = true;
        }

        private void FrameScroll_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_panning) return;
            var p = e.GetPosition(FrameScroll);
            FrameScroll.ScrollToHorizontalOffset(_panStartH - (p.X - _panStart.X));
            FrameScroll.ScrollToVerticalOffset(_panStartV - (p.Y - _panStart.Y));
            e.Handled = true;
        }

        private void FrameScroll_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || !_panning) return;
            _panning = false;
            FrameScroll.ReleaseMouseCapture();
            FrameHost.Cursor = System.Windows.Input.Cursors.Cross;
            SyncCrosshair(e.GetPosition(FrameScroll));   // 平移结束把十字重新对齐到当前鼠标
            e.Handled = true;
        }

        // ============ 坐标换算:全部相对 FrameImageCtl,一步除法,无黑边概念 ============
        private double ImgScale()
        {
            var bs = Vm?.FrameImage;
            if (bs == null || FrameImageCtl.ActualWidth < 1 || bs.PixelWidth < 1) return 0;
            return FrameImageCtl.ActualWidth / bs.PixelWidth;
        }

        private (int px, int py, bool ok) ToImage(WPoint p)
        {
            var bs = Vm?.FrameImage;
            double s = ImgScale();
            if (bs == null || s <= 0) return (0, 0, false);
            int x = (int)(p.X / s), y = (int)(p.Y / s);
            return (x, y, x >= 0 && y >= 0 && x < bs.PixelWidth && y < bs.PixelHeight);
        }

        // ============ 鼠标(按下冻结快照 → 松手裁快照,所见即所得) ============
        private void FrameHost_Click(object sender, MouseButtonEventArgs e)
        {
            if (Vm == null) return;
            var (px, py, ok) = ToImage(e.GetPosition(FrameImageCtl));
            if (!ok) return;

            if (Vm.IsColorPickerTab) { Vm.PickAt(px, py); return; }

            _selStart = e.GetPosition(FrameImageCtl);
            Vm.BeginRegionCapture();
            FrameHost.CaptureMouse();
        }

        private void FrameHost_MouseMove(object sender, MouseEventArgs e)
        {
            if (_panning) return;   // 中键平移时不刷新十字线/放大镜，避免画面抖动
            var p = e.GetPosition(FrameImageCtl);
            var (px, py, ok) = ToImage(p);
            if (ok) Vm?.OnFrameMouseMove(px, py);

            DrawCrosshairAt(p);

            if (_selStart != null)
            {
                SelRect.Visibility = Visibility.Visible;
                Canvas.SetLeft(SelRect, Math.Min(_selStart.Value.X, p.X));
                Canvas.SetTop(SelRect, Math.Min(_selStart.Value.Y, p.Y));
                SelRect.Width = Math.Abs(p.X - _selStart.Value.X);
                SelRect.Height = Math.Abs(p.Y - _selStart.Value.Y);
            }
        }

        private void FrameHost_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (Vm == null || _selStart == null) return;
            FrameHost.ReleaseMouseCapture();
            var start = _selStart.Value;
            _selStart = null;
            SelRect.Visibility = Visibility.Collapsed;

            var (x1, y1, ok1) = ToImage(start);
            var (x2, y2, ok2) = ToImage(e.GetPosition(FrameImageCtl));
            if (!ok1 || !ok2) { Vm.CancelRegionCapture(); return; }

            int x = Math.Min(x1, x2), y = Math.Min(y1, y2);
            int w = Math.Abs(x2 - x1), h = Math.Abs(y2 - y1);
            if (w < 8 || h < 8) { Vm.CancelRegionCapture(); return; }
            Vm.CaptureRegion(x, y, w, h);
        }

        private void FrameHost_MouseLeave(object sender, MouseEventArgs e)
        {
            CrossV.Visibility = CrossH.Visibility = Visibility.Collapsed;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Vm is { IsFrozen: true })
            {
                Vm.ToggleFreezeCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
