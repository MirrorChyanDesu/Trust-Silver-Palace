using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrustSP.ViewModels;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;   // 全局引用了 WinForms，必须别名
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using WPoint = System.Windows.Point;

namespace TrustSP.Views
{
    /// <summary>
    /// 图像编辑器窗口 —— 画布交互部分：滚轮锚点缩放、移动工具（平移 / 图集画布拖图层）、
    /// 各工具按下-移动-松开、空格平移、双击（游戏画布=剪裁到选区 / 图集画布=裁剪当前图层）。
    /// </summary>
    public partial class ImageEditorWindow
    {
        // ============ 滚轮缩放( ④ 以鼠标位置为锚点) ============
        private void EditorScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var vm = Vm;
            if (vm?.EditorImage == null) return;
            e.Handled = true;

            // 1) 缩放前:记录鼠标在视口中的位置 + 鼠标指向的图像像素坐标
            var mouse = e.GetPosition(EditorScroll);
            var imgPos = e.GetPosition(ImageHost);
            double px = imgPos.X / vm.Scale, py = imgPos.Y / vm.Scale;

            // 2) 计算新比例(与放大/缩小按钮相同的 0.5~8 限幅)
            double newScale = e.Delta > 0 ? Math.Min(8.0, vm.Scale * 1.2) : Math.Max(0.5, vm.Scale / 1.2);
            if (Math.Abs(newScale - vm.Scale) < 1e-9) return;
            vm.Scale = newScale; // 触发布局重算 + 选区重绘

            EditorScroll.UpdateLayout();

            // 3) 布局更新后回设滚动偏移:让刚才那个图像像素仍停留在鼠标下面
            double newImgW = vm.EditorImage.PixelWidth * newScale;
            double newImgH = vm.EditorImage.PixelHeight * newScale;
            double vpW = EditorScroll.ViewportWidth, vpH = EditorScroll.ViewportHeight;
            if (newImgW > vpW) EditorScroll.ScrollToHorizontalOffset(px * newScale - mouse.X);
            if (newImgH > vpH) EditorScroll.ScrollToVerticalOffset(py * newScale - mouse.Y);
        }

        // ============ 鼠标按下 ============
        private void EditorGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null || e.ClickCount != 1) return;

            // 移动工具：图集画布 → 点中图层拖动；否则平移
            if (IsMoveTool)
            {
                //   图集画布：先试"点中图层"（命中透明像素会穿透到下层）
                if (vm.IsAtlasCanvas)
                {
                    var (lpx, lpy, lok) = Hit(e);
                    if (lok && vm.BeginMoveLayer(lpx, lpy))
                    {
                        EditorEventGrid.CaptureMouse();
                        return;
                    }
                }
                _panLast = e.GetPosition(EditorScroll);
                EditorEventGrid.CaptureMouse();
                return;
            }

            var (px, py, ok) = Hit(e);

            //  ③ 移动选区:点在已有选区内才开始拖动,只改 X/Y
            if (IsMoveSelTool)
            {
                if (!ok || vm.HasFreeformSelection || vm.SelRectPx is not { } r
                    || px < r.X || py < r.Y || px >= r.X + r.Width || py >= r.Y + r.Height) return;
                _moveGrabOffset = (px - r.X, py - r.Y);
                EditorEventGrid.CaptureMouse();
                return;
            }

            if (!ok) return;

            if (IsPickTool) { vm.PickAt(px, py); return; }
            if (IsFillTool) { vm.FillAt(px, py); return; }

            //   Shift 加选 / Alt 减选:把当前修饰键状态传给魔术棒(PS 同款)
            if (IsMagicWandTool)
            {
                var mods = Keyboard.Modifiers;
                vm.MagicWandAt(px, py, mods.HasFlag(ModifierKeys.Shift), mods.HasFlag(ModifierKeys.Alt));
                return;
            }

            if (IsBrushTool)
            {
                vm.BeginBrushStroke(px, py);
                EditorEventGrid.CaptureMouse();
                return;
            }

            // 只有矩形/圆形工具进入拖框，其他工具不得在松手时误建选区。
            if (!vm.IsRectOrCircleTool) return;
            _selStart = new WPoint(px, py);
            EditorEventGrid.CaptureMouse();
        }

        // ============ 鼠标移动 ============
        private void EditorGrid_MouseMove(object sender, MouseEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            // 移动画布:平移
            if (_panLast != null && e.LeftButton == MouseButtonState.Pressed)
            {
                var cur = e.GetPosition(EditorScroll);
                EditorScroll.ScrollToHorizontalOffset(EditorScroll.HorizontalOffset - (cur.X - _panLast.Value.X));
                EditorScroll.ScrollToVerticalOffset(EditorScroll.VerticalOffset - (cur.Y - _panLast.Value.Y));
                _panLast = cur;
                return;
            }

            //   图集画布拖动图层：坐标直接取 ImageHost 相对位置 / Scale（拖出画布边缘仍可移动，边界在 VM 内不裁）
            if (vm.IsMovingLayer && e.LeftButton == MouseButtonState.Pressed)
            {
                var p = e.GetPosition(ImageHost);
                vm.MoveActiveLayerTo((int)(p.X / vm.Scale), (int)(p.Y / vm.Scale));
                return;
            }

            if (vm.IsBrushStrokeActive)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { vm.EndBrushStroke(); return; }
                var brushHit = Hit(e);
                if (brushHit.ok) vm.ContinueBrushStroke(brushHit.px, brushHit.py);
                return;
            }

            //  ③ 移动选区:拖动时只改 X/Y,宽高与形状不变;
            // 直接取相对 ImageHost 的坐标(允许鼠标短暂拖出图外,由 MoveSelectionTo 内部 Clamp 收敛)
            if (IsMoveSelTool && _moveGrabOffset != null && e.LeftButton == MouseButtonState.Pressed)
            {
                var p = e.GetPosition(ImageHost);
                var (ox, oy) = _moveGrabOffset.Value;
                vm.MoveSelectionTo((int)(p.X / vm.Scale) - ox, (int)(p.Y / vm.Scale) - oy);
                return;
            }

            var (px, py, ok) = Hit(e);
            if (ok) vm.OnImageMouseMove(px, py); // 放大镜读数

            //  ② 矩形/圆形拖框预览:与 MouseUp 共用 CalcSelRect(含 Shift 等比、边界限制)
            if (_selStart != null && e.LeftButton == MouseButtonState.Pressed && ok)
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                var (x, y, w, h) = CalcSelRect(_selStart.Value, px, py, shift, vm);
                DrawPreview(x, y, w, h, vm.Scale);
            }
        }

        // ============ 鼠标松开 ============
        private void EditorGrid_MouseUp(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            EditorEventGrid.ReleaseMouseCapture();

            if (_panLast != null) { _panLast = null; return; }

            //   图集画布拖动图层结束
            if (vm.IsMovingLayer) { vm.EndMoveLayer(); return; }

            if (vm.IsBrushStrokeActive) { vm.EndBrushStroke(); return; }

            //  ③ 移动选区结束:坐标已在拖动过程中实时提交,无需额外处理
            if (_moveGrabOffset != null) { _moveGrabOffset = null; return; }

            if (_selStart != null)
            {
                var start = _selStart.Value;
                _selStart = null;
                var (px, py, ok) = Hit(e);
                if (ok)
                {
                    bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                    var (x, y, w, h) = CalcSelRect(start, px, py, shift, vm);
                    if (w > 1 && h > 1) vm.CompleteRect(x, y, w, h, IsCircleTool);
                    else RedrawSel();
                }
                else RedrawSel();
            }
        }

        private void EditorGrid_MouseLeave(object sender, MouseEventArgs e) { }

        /// <summary>空格平移结束后恢复光标：清全局覆盖 → 清画布子树所有手形 → 清滚动层/窗口层 → 按当前工具重设。</summary>
        private void RestoreCursorAfterPan()
        {
            Mouse.OverrideCursor = null;                                          // ① 全局覆盖层
            ClearHandInSubtree(EditorEventGrid);                                  // ② 画布子树里任何元素的手形（不管当初设在哪一层）
            if (EditorScroll.Cursor == Cursors.Hand) EditorScroll.Cursor = null;  // ③ 滚动容器
            if (Cursor == Cursors.Hand) Cursor = null;                            // ④ 窗口本身
            EditorEventGrid.Cursor = GetCursorForCurrentState();                  // ⑤ 按当前工具重设
        }

        /// <summary>递归清掉视觉树里的手形光标。只动手形，不影响按钮等其他光标设计。</summary>
        private static void ClearHandInSubtree(DependencyObject d)
        {
            if (d is FrameworkElement fe && fe.Cursor == Cursors.Hand) fe.Cursor = null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                ClearHandInSubtree(VisualTreeHelper.GetChild(d, i));
        }

        /// <summary>按「当前工具」算出此刻该显示的光标（工具布尔属性大部分在 Window 上，只有 IsRectOrCircleTool 在 VM 上）。</summary>
        private Cursor GetCursorForCurrentState()
        {
            var vm = Vm;
            if (vm == null) return Cursors.Arrow;
            if (IsMoveTool) return Cursors.SizeAll;          // 移动工具：平移画布 / 拖动图层
            if (IsMoveSelTool) return Cursors.Arrow;         // 移动选区：拖动已有选区
            if (IsBrushTool) return Cursors.Pen;             // 画笔
            if (vm.IsRectOrCircleTool) return Cursors.Cross; // 矩形/圆形选框（这个在 VM 上，保留 vm.）
            return Cursors.Arrow;                            // 取色 / 填充 / 魔棒等
        }

        // ============ 空格拖拽平移画布 + 双击 ============
        private void EditorScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            // 空格+左键:开始平移画布,优先级高于所有工具
            if (_spaceDown)
            {
                _panning = true;
                _panOrigin = e.GetPosition(EditorScroll);
                _panH0 = EditorScroll.HorizontalOffset;
                _panV0 = EditorScroll.VerticalOffset;
                EditorEventGrid.CaptureMouse();
                e.Handled = true;
                return;
            }

            // 双击且有选区：图集画布 = 裁剪当前图层到选区；游戏画布 = 剪裁到选区
            if (e.ClickCount == 2 && vm.HasSelection)
            {
                bool done = vm.IsAtlasCanvas ? vm.CropLayerToSelection() : vm.CropToSelection();
                if (done) e.Handled = true;
            }
        }

        private void EditorScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_panning) return;
            var cur = e.GetPosition(EditorScroll);
            EditorScroll.ScrollToHorizontalOffset(_panH0 - (cur.X - _panOrigin.X));
            EditorScroll.ScrollToVerticalOffset(_panV0 - (cur.Y - _panOrigin.Y));
            e.Handled = true;
        }

        private void EditorScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_panning) return;
            _panning = false;
            EditorEventGrid.ReleaseMouseCapture();
            // 空格先于鼠标松开时,KeyUp 因 _panning=true 跳过了恢复,这里补上
            if (!_spaceDown && _cursorBackup != null)
            {
                EditorEventGrid.Cursor = _cursorBackup;
                _cursorBackup = null;
            }
            e.Handled = true;
        }


        /// <summary>
        /// 松开空格 → 恢复光标。
        /// 用 OnPreviewKeyUp（隧道事件，窗口永远第一个收到）而不是 OnKeyUp：
        /// 焦点落在按钮/输入框上时，空格 KeyUp 会被它们的类处理标记 Handled，OnKeyUp 根本不会执行。
        /// </summary>
        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            base.OnPreviewKeyUp(e);
            if (e.Key == Key.Space)
            {
                _spaceDown = false;
                RestoreCursorAfterPan();
            }
        }
    }
}
