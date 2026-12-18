using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using TrustSP.ViewModels;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using WPoint = System.Windows.Point;

namespace TrustSP.Views
{
    /// <summary>
    /// 图像编辑器窗口 —— 选区部分：常驻选区绘制（矩形/椭圆/反选遮罩/魔棒蚂蚁线）、坐标换算、工具判定。
    /// 图集画布上也显示矩形选区（用于「裁剪图层」）；魔棒选区在图集画布上不可能出现（VM 有入口拦截）。
    /// </summary>
    public partial class ImageEditorWindow
    {
        // ============ 选区常驻绘制(虚线框/圆 + 反选遮罩 + 魔棒蚂蚁线) ============
        private void RedrawSel()
        {
            var vm = _hooked ?? Vm;
            if (vm == null) return;
            HideInv();
            //   魔棒自由选区:用 Path 画蚂蚁线(黑白各一条,错开相位,任何缩放都是 1px)
            if (vm.HasFreeformSelection && vm.SelContours is { Length: > 0 } contours && vm.EditorImage != null)
            {
                // 隐藏旧的半透明高亮(SelectionOverlay 现已恒为 null)与矩形/椭圆框
                FreeformSelImage.Visibility = Visibility.Collapsed;
                SelRect.Visibility = SelEllipse.Visibility = Visibility.Collapsed;
                //   用 RedrawSel 同一套缩放系数(横向/纵向均 = vm.Scale)
                double sx = vm.Scale;
                double sy = vm.Scale;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var c in contours)
                    {
                        if (c.Length < 2) continue;
                        ctx.BeginFigure(new WPoint(c[0].X * sx, c[0].Y * sy), true, true);
                        for (int i = 1; i < c.Length; i++)
                            ctx.LineTo(new WPoint(c[i].X * sx, c[i].Y * sy), true, false);
                    }
                }
                geo.Freeze();
                foreach (var p in new[] { AntsWhite, AntsBlack })
                {
                    p.Data = geo;
                    p.Visibility = Visibility.Visible;
                }
                StartAntsMarch();
                return;
            }
            // 没有 freeform 选区:收起蚂蚁线、停动画
            foreach (var p in new[] { AntsWhite, AntsBlack })
            {
                p.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                p.Visibility = Visibility.Collapsed;
            }
            // 保留原有 FreeformSelImage 同步(SelectionOverlay 现在恒为 null,此处无可见影响,防止回退)
            FreeformSelImage.Source = vm.SelectionOverlay;
            FreeformSelImage.Visibility = vm.HasFreeformSelection ? Visibility.Visible : Visibility.Collapsed;
            if (vm.HasFreeformSelection)
            {
                SelRect.Visibility = SelEllipse.Visibility = Visibility.Collapsed;
                return;
            }
            if (vm.SelRectPx is not { } r || vm.EditorImage == null)
            {
                if (_selStart == null) SelRect.Visibility = SelEllipse.Visibility = Visibility.Collapsed;
                return;
            }
            double s = vm.Scale;
            double ix = vm.EditorImage.PixelWidth * s, iy = vm.EditorImage.PixelHeight * s;
            double x = r.X * s, y = r.Y * s, w = r.Width * s, h = r.Height * s;
            if (vm.SelInverted)
            {
                ShowInv(InvTop, 0, 0, ix, Math.Max(0, y));
                ShowInv(InvBottom, 0, y + h, ix, Math.Max(0, iy - (y + h)));
                ShowInv(InvLeft, 0, y, Math.Max(0, x), h);
                ShowInv(InvRight, x + w, y, Math.Max(0, ix - (x + w)), h);
            }
            if (vm.SelIsCircle)
            {
                SelRect.Visibility = Visibility.Collapsed;
                SelEllipse.Visibility = Visibility.Visible;
                SelEllipse.SetValue(Canvas.LeftProperty, x);
                SelEllipse.SetValue(Canvas.TopProperty, y);
                SelEllipse.Width = w;
                SelEllipse.Height = h;
            }
            else
            {
                SelEllipse.Visibility = Visibility.Collapsed;
                SelRect.Visibility = Visibility.Visible;
                SelRect.SetValue(Canvas.LeftProperty, x);
                SelRect.SetValue(Canvas.TopProperty, y);
                SelRect.Width = w;
                SelRect.Height = h;
            }
        }
        /// <summary>黑白两条错开 4px,各自流动 8px(一个周期)后无缝循环 —— PS 同款</summary>
        private void StartAntsMarch()
        {
            foreach (var (p, off) in new[] { (AntsWhite, 0.0), (AntsBlack, 4.0) })
            {
                var a = new DoubleAnimation(off, off + 8, TimeSpan.FromSeconds(0.6))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                p.BeginAnimation(Shape.StrokeDashOffsetProperty, a);
            }
        }
        private void ShowInv(System.Windows.Shapes.Rectangle el, double x, double y, double w, double h)
        {
            if (w <= 0.5 || h <= 0.5)
            {
                el.Visibility = Visibility.Collapsed;
                return;
            }
            el.SetValue(Canvas.LeftProperty, x);
            el.SetValue(Canvas.TopProperty, y);
            el.Width = w;
            el.Height = h;
            el.Visibility = Visibility.Visible;
        }
        private void HideInv() => InvTop.Visibility = InvBottom.Visibility = InvLeft.Visibility = InvRight.Visibility = Visibility.Collapsed;

        // ============ 坐标换算(基准 = ImageHost,图片与画布共同原点) ============
        private (int px, int py, bool ok) Hit(MouseEventArgs e)
        {
            var vm = Vm;
            if (vm?.EditorImage == null || vm.Scale <= 0) return (0, 0, false);
            var pos = e.GetPosition(ImageHost);
            int px = (int)(pos.X / vm.Scale);
            int py = (int)(pos.Y / vm.Scale);
            return (px, py, px >= 0 && py >= 0 && px < vm.EditorImage.PixelWidth && py < vm.EditorImage.PixelHeight);
        }
        //  ② 共用的选区几何计算:MouseMove 预览与 MouseUp 最终结果调用同一方法,
        // 保证预览是正圆、松手后还是正圆,不会变形。
        // - 普通拖动:自由矩形/椭圆
        // - 按住 Shift:宽高取相同值(正方形/正圆),保留拖动方向
        // - 限制选区不超出图片边界
        private (int x, int y, int w, int h) CalcSelRect(WPoint start, int px, int py, bool shift, ScreenshotEditorViewModel vm)
        {
            int sx = (int)start.X, sy = (int)start.Y;
            var img = vm.EditorImage!;
            int imgW = img.PixelWidth, imgH = img.PixelHeight;
            int dx = px - sx, dy = py - sy;
            if (shift)
            {
                int side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                // 边长限制:从起点出发,沿拖动方向最多到图片边缘
                int maxSide = Math.Min(
                    dx >= 0 ? imgW - sx : sx, // 向左拖:左边缘最多到 x=0
                    dy >= 0 ? imgH - sy : sy); // 向上拖:上边缘最多到 y=0
                side = Math.Clamp(side, 0, Math.Max(0, maxSide));
                dx = Math.Sign(dx) * side;
                dy = Math.Sign(dy) * side;
            }
            else
            {
                // 自由矩形:限制不超出图片
                dx = Math.Clamp(dx, -sx, imgW - sx);
                dy = Math.Clamp(dy, -sy, imgH - sy);
            }
            int x = Math.Min(sx, sx + dx), y = Math.Min(sy, sy + dy);
            return (x, y, Math.Abs(dx), Math.Abs(dy));
        }
        //  ② 拖框预览绘制(MoveMove 预览专用,统一形状切换逻辑)
        private void DrawPreview(int x, int y, int w, int h, double scale)
        {
            var el = IsCircleTool ? (FrameworkElement)SelEllipse : SelRect;
            var other = IsCircleTool ? (FrameworkElement)SelRect : SelEllipse;
            other.Visibility = Visibility.Collapsed;
            el.Visibility = Visibility.Visible;
            el.SetValue(Canvas.LeftProperty, x * scale);
            el.SetValue(Canvas.TopProperty, y * scale);
            el.Width = w * scale;
            el.Height = h * scale;
        }
        private bool IsCircleTool => Vm?.IsCircleTool == true;
        private bool IsMoveTool => Vm?.IsMoveTool == true;
        private bool IsMoveSelTool => Vm?.IsMoveSelectionTool == true; //  ③
        private bool IsPickTool => Vm?.IsPickTool == true;
        private bool IsFillTool => Vm?.IsFillTool == true;
        private bool IsMagicWandTool => Vm?.IsMagicWandTool == true;
        private bool IsBrushTool => Vm?.IsBrushTool == true;
    }
}
