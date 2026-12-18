using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Presentation;
using TrustSP.Models.Toolkit;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Toolkit;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point2f = OpenCvSharp.Point2f;
using Rect = OpenCvSharp.Rect;

namespace TrustSP.ViewModels
{
    /// <summary>图像编辑器 VM —— 选区（矩形/圆形/魔棒）/ 反选 / 删除选区 / 删除选区外 / 自动剪裁 / 微调。</summary>
    public partial class ScreenshotEditorViewModel
    {
        // ============ 选区 ============
        private void FireSel()
        {
            // 【蚂蚁线】把轮廓数据推给窗口(SelContours),由窗口负责画虚线/动画;
            // 矩形/圆形选区没有自由轮廓,仍走 SelectionVisualChanged 让窗口按几何重绘。
            ShowSelectionOverlay();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasFreeformSelection));
            SelectionVisualChanged?.Invoke();
        }

        /// <summary>选区变化后调用:把魔棒轮廓数据推出去(null = 无自由选区,窗口清掉蚂蚁线)。</summary>
        private void ShowSelectionOverlay()
        {
            if (_selectionMask == null || _selectionMask.Empty())
            {
                SelContours = null;
                return;
            }
            // 蚂蚁线取"像素外沿"边界(与裁剪同源),不再用 FindContours(像素中心会内缩半像素)
            SelContours = ScreenEditorOps.MaskEdgePolygons(_selectionMask)?.ToArray();
        }

        private void ClearSelection()
        {
            SelRectPx = null;
            SelIsFreeform = false;
            SelInverted = false;
            _selectionMask?.Dispose();
            _selectionMask = null;
            FireSel();
        }

        /// <summary>矩形/圆形拖完:选区保留(虚线常驻)。</summary>
        public void CompleteRect(int x, int y, int w, int h, bool isCircle)
        {
            _selectionMask?.Dispose();
            _selectionMask = null;
            SelRectPx = new OpenCvSharp.Rect(x, y, w, h);
            SelIsCircle = isCircle;
            SelIsFreeform = false;
            SelInverted = false;
            RectResult = $"{x},{y},{w},{h}";
            StatusText = $"{(isCircle ? "圆形" : "矩形")}选区 {RectResult} — 可反选/删除选区/删除选区外/自动剪裁";
            FireSel();
        }

        /// <summary>魔术棒:按容差选中点击位置的四连通连续区域。
        /// addMode=Shift 按住 → 加选(并集);altMode=Alt 按住 → 减选(差集);默认替换(PS 同款)。
        /// 注:本工程反选是直接把 _selectionMask 取反(bitwise_not 物化),所以加选/减选分支不用再判 SelInverted。</summary>
        public void MagicWandAt(int px, int py, bool addMode = false, bool altMode = false)
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null) return;
            var started = DateTime.UtcNow;
            _log.LogDebug($"[图像编辑] 魔术棒入口: ({px},{py}), 容差={FillTolerance}, add={addMode}, alt={altMode}");
            var newMask = ScreenEditorOps.MagicWandSelection(_editMat, px, py, FillTolerance, out var bounds);
            if (newMask == null)
            {
                StatusText = "魔术棒未生成有效选区";
                _log.LogWarning($"[图像编辑] 魔术棒未生成有效选区: ({px},{py}), 容差={FillTolerance}");
                return;
            }
            // Shift 加选 / Alt 减选 / 默认替换
            if (addMode && _selectionMask != null && !_selectionMask.IsDisposed && _selectionMask.Size() == newMask.Size())
            {
                Cv2.BitwiseOr(_selectionMask, newMask, _selectionMask); // 并集
                newMask.Dispose();
            }
            else if (altMode && _selectionMask != null && !_selectionMask.IsDisposed && _selectionMask.Size() == newMask.Size())
            {
                using var inv = new Mat();
                Cv2.BitwiseNot(newMask, inv);
                Cv2.BitwiseAnd(_selectionMask, inv, _selectionMask); // 差集
                newMask.Dispose();
            }
            else
            {
                _selectionMask?.Dispose();
                _selectionMask = newMask; // 普通点击:替换
                SelInverted = false;
            }
            // 加选/减选后包围盒可能变化,重新计算
            bounds = Cv2.BoundingRect(_selectionMask!);
            SelRectPx = bounds;
            SelIsCircle = false;
            SelIsFreeform = true;
            RectResult = $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}";
            int count = Cv2.CountNonZero(_selectionMask!);
            StatusText = $"魔术棒已选中 {count} 像素 — 可删除选区/删除选区外/自动剪裁";
            FireSel();
            _log.LogDebug($"[图像编辑] 魔术棒完成: 包围盒={RectResult}, 像素={count}, 耗时={(DateTime.UtcNow - started).TotalMilliseconds:F1}ms");
        }

        /// <summary>
        /// 移动选区 — 只改 X/Y;宽高、矩形/圆形类型与反选状态全部保留;
        /// 边界按「当前显示的画布」算：游戏画布=编辑图，图集画布=合成画布（用于裁剪图层）。
        /// </summary>
        public void MoveSelectionTo(int newX, int newY)
        {
            if (SelRectPx is not { } r || HasFreeformSelection) return;
            var img = EditorImage;
            if (img == null) return;
            int x = Math.Clamp(newX, 0, Math.Max(0, img.PixelWidth - r.Width));
            int y = Math.Clamp(newY, 0, Math.Max(0, img.PixelHeight - r.Height));
            if (x == r.X && y == r.Y) return; // 没动就不刷新
            SelRectPx = new OpenCvSharp.Rect(x, y, r.Width, r.Height); // 宽高不变
            RectResult = $"{x},{y},{r.Width},{r.Height}"; // 同步"复制选框"
            FireSel(); // SelIsCircle / SelInverted 均未动,窗口重绘虚线+反选遮罩即可
        }

        [RelayCommand]
        private void InvertSelection()
        {
            // 【魔术棒反选】不规则选区直接对 mask 按位取反(与参考工具一致),保留 SelIsFreeform;
            // 矩形/圆形仍走原有的 SelInverted 标记(不破坏"删选区外/填选区外"的几何语义)。
            if (HasFreeformSelection && _selectionMask != null && !_selectionMask.Empty())
            {
                Cv2.BitwiseNot(_selectionMask, _selectionMask);
                SelInverted = !SelInverted; // 记录状态,便于撤销回滚与状态提示
                var bounds = Cv2.BoundingRect(_selectionMask);
                SelRectPx = bounds;
                RectResult = $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}";
                FireSel();
                StatusText = $"魔术棒已反选:选中 {Cv2.CountNonZero(_selectionMask)} 像素";
                return;
            }
            if (SelRectPx == null)
            {
                StatusText = "先用矩形/圆形/魔术棒工具建立选区";
                return;
            }
            SelInverted = !SelInverted;
            FireSel();
            StatusText = SelInverted ? "已反选:操作作用于选区外" : "已取消反选";
        }

        [RelayCommand]
        private void ClearSel()
        {
            ClearSelection();
            StatusText = "已取消选区";
        }

        /// <summary>
        /// Del / 删除选区:把选区内的像素**填充为当前背景色**(参考工具语义),而不是变透明。
        /// 背景色取背景色块(16_2),BGR 顺序写入。走 PushUndo,可 Ctrl+Z 撤销。
        /// </summary>
        [RelayCommand]
        private void DeleteSelected()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null)
            {
                StatusText = "没有可编辑的图片";
                return;
            }
            if (!HasSelection)
            {
                StatusText = "先用矩形/圆形/魔术棒工具建立选区";
                return;
            }
            using var keep = BuildKeepMask(_editMat.Size());
            if (keep.Empty() || Cv2.CountNonZero(keep) == 0)
            {
                StatusText = "选区为空";
                return;
            }
            PushUndo();
            var (r, g, b) = ReadBackgroundColor();
            _editMat.SetTo(new Scalar(b, g, r), keep); // 选区填充背景色
            _dirtySinceSave = true;
            RefreshImage();
            StatusText = $"已删除选区并填充背景色 #{r:X2}{g:X2}{b:X2}(可撤销)";
            _log.LogDebug($"[图像编辑] 删除选区 → 填充背景色 #{r:X2}{g:X2}{b:X2}");
        }

        /// <summary>读取背景色(16_2 背景色块),删除选区时用它填充;非法值回落为白色。</summary>
        private (byte r, byte g, byte b) ReadBackgroundColor()
        {
            var hex = BackgroundRgbInput.TrimStart('#');
            if (hex.Length == 6)
            {
                try
                {
                    return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex[4..], 16));
                }
                catch (Exception) { }
            }
            return (255, 255, 255);
        }

        /// <summary>构造"保留区"掩膜:选区形状=255;反选后取反。</summary>
        private Mat BuildKeepMask(OpenCvSharp.Size size)
        {
            if (HasFreeformSelection && _selectionMask != null && _selectionMask.Size() == size) return _selectionMask.Clone();
            var keep = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
            if (SelRectPx is { } r)
            {
                if (SelIsCircle)
                {
                    Cv2.Ellipse(keep, new OpenCvSharp.Point(r.X + r.Width / 2, r.Y + r.Height / 2), new OpenCvSharp.Size(r.Width / 2, r.Height / 2), 0, 0, 360, Scalar.All(255), -1);
                }
                else
                {
                    Cv2.Rectangle(keep, r, Scalar.All(255), -1);
                }
                if (SelInverted) Cv2.BitwiseNot(keep, keep);
            }
            return keep;
        }

        private void EnsureMask()
        {
            if (_editMat == null) return;
            if (_mask == null || _mask.Size() != _editMat.Size())
            {
                _mask?.Dispose();
                _mask = new Mat(_editMat.Size(), MatType.CV_8UC1, Scalar.All(255));
            }
        }

        [RelayCommand]
        private void DeleteOutside()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null || !HasSelection)
            {
                StatusText = "先用矩形/圆形/魔术棒工具建立选区";
                return;
            }
            PushUndo();
            EnsureMask();
            using var keep = BuildKeepMask(_editMat.Size());
            Cv2.BitwiseAnd(_mask!, keep, _mask!); // 选区外透明
            RefreshImage();
            StatusText = "选区外已删除(透明),保存 PNG 保留透明";
        }

        // ============ 自动剪裁 ============
        [RelayCommand]
        private void AutoCrop()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null) return;
            if (HasSelection)
            {
                CropToSelection();
                return;
            }
            if (_mask != null)
            {
                var rect = Cv2.BoundingRect(_mask);
                if (rect.Width <= 1 || rect.Height <= 1)
                {
                    StatusText = "没有可见内容可裁剪";
                    return;
                }
                PushUndo();
                CropBoth(rect);
                RefreshImage();
                StatusText = $"已按非透明内容裁剪 → {_editMat!.Width}×{_editMat.Height}";
                return;
            }
            var cropped = ScreenEditorOps.AutoCrop(_editMat, CropTolerance);
            if (cropped == null)
            {
                StatusText = $"自动剪裁无效:四角颜色不一致(容差 {CropTolerance})或无前景";
                return;
            }
            PushUndo();
            lock (_editMatLock)
            {
                _editMat.Dispose();
                _editMat = cropped;
            }
            Scale = 1.0;
            RefreshImage();
            StatusText = $"已剪裁 → {_editMat.Width}×{_editMat.Height}";
        }

        /// <summary>剪裁到当前选区(矩形/圆形/魔术棒)。成功返回 true。</summary>
        public bool CropToSelection()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return false;
            }
            if (_editMat == null || SelRectPx is not { } r) return false;
            bool circle = SelIsCircle;
            bool freeform = HasFreeformSelection;
            r = ClampRect(r);
            using var originalKeep = freeform ? BuildKeepMask(_editMat.Size()) : null;
            PushUndo();
            CropBoth(r);
            if (circle || freeform)
            {
                EnsureMask();
                if (freeform && originalKeep != null)
                {
                    using var croppedKeep = new Mat(originalKeep, r).Clone();
                    Cv2.BitwiseAnd(_mask!, croppedKeep, _mask!); // 不规则选区外透明
                }
                else if (circle)
                {
                    using var keep = new Mat(_editMat!.Size(), MatType.CV_8UC1, Scalar.All(0));
                    Cv2.Ellipse(keep, new OpenCvSharp.Point(r.Width / 2, r.Height / 2), new OpenCvSharp.Size(r.Width / 2, r.Height / 2), 0, 0, 360, Scalar.All(255), -1);
                    Cv2.BitwiseAnd(_mask!, keep, _mask!); // 圆外透明
                }
            }
            ClearSelection();
            Scale = 1.0;
            RectResult = $"{r.X},{r.Y},{r.Width},{r.Height}";
            RefreshImage();
            StatusText = $"已裁剪到选区 → {_editMat!.Width}×{_editMat.Height}{((circle || freeform) ? ",选区外已透明" : "")}";
            return true;
        }

        /// <summary>方向键微调选区：默认整体移动 1px；resize=true 时改右下边（调整大小）。边界按当前画布算。</summary>
        public void NudgeSelection(int dx, int dy, bool resize = false)
        {
            var img = EditorImage;
            if (img == null || SelRectPx is not { } r) return;
            int x = r.X, y = r.Y, w = r.Width, h = r.Height;
            if (resize)
            {
                w = Math.Clamp(w + dx, 1, img.PixelWidth - x); // 左上角不动，改宽高
                h = Math.Clamp(h + dy, 1, img.PixelHeight - y);
            }
            else
            {
                x = Math.Clamp(x + dx, 0, img.PixelWidth - w); // 整体平移，不出图
                y = Math.Clamp(y + dy, 0, img.PixelHeight - h);
            }
            SelRectPx = new OpenCvSharp.Rect(x, y, w, h);
            RectResult = $"{x},{y},{w},{h}";
            FireSel(); // 窗口重绘虚线框（同 CompleteRect 末尾）
            StatusText = $"选区 {RectResult} — 方向键移动 / Shift+方向键改大小 / 复制ROI";
        }

        /// <summary>复制 ROI：x1,y1,x2,y2 格式（与图3那个工具一致），可直接填进模板匹配。</summary>
        [RelayCommand]
        private void CopyRoi()
        {
            if (_editMat == null || SelRectPx is not { } r || r.Width <= 0) return;
            string s = $"{r.X},{r.Y},{r.Right},{r.Bottom}";
            try
            {
                System.Windows.Clipboard.SetText(s);
            }
            catch
            {
                StatusText = "复制失败:剪贴板被占用";
                return;
            }
            StatusText = $"ROI 已复制 {s}（x1,y1,x2,y2）— 可直接用于模板匹配";
        }

        private void CropBoth(OpenCvSharp.Rect r)
        {
            var cm = new Mat(_editMat!, r).Clone();
            lock (_editMatLock)
            {
                _editMat!.Dispose();
                _editMat = cm;
            }
            if (_mask != null)
            {
                var mk = new Mat(_mask, r).Clone();
                _mask.Dispose();
                _mask = mk;
            }
        }

        private OpenCvSharp.Rect ClampRect(OpenCvSharp.Rect r)
        {
            int x = Math.Clamp(r.X, 0, Math.Max(0, _editMat!.Width - 1));
            int y = Math.Clamp(r.Y, 0, Math.Max(0, _editMat.Height - 1));
            int w = Math.Clamp(r.Width, 1, _editMat.Width - x);
            int h = Math.Clamp(r.Height, 1, _editMat.Height - y);
            return new OpenCvSharp.Rect(x, y, w, h);
        }
    }
}
