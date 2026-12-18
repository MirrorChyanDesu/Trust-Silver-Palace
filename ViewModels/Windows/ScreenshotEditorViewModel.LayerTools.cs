using System;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Models.Toolkit;
using Rect = OpenCvSharp.Rect;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 图像编辑器 VM —— 图层工具：裁剪当前图层（选区裁剪 / 去透明边）、一键排布、图集间距、内联重命名。
    /// </summary>
    public partial class ScreenshotEditorViewModel
    {
        /// <summary>图集间距（0~100）：「一键排布」与「导出图集」共用同一个值（默认 10）。</summary>
        public int AtlasGap
        {
            get => Math.Clamp(_cfg.AtlasExportGap, 0, 100);
            set
            {
                _cfg.AtlasExportGap = Math.Clamp(value, 0, 100);
                OnPropertyChanged();
            }
        }

        /// <summary>内联重命名入口（窗口双击图层时调用）：校验 + 入撤销栈 + 改名。成功返回 null，失败返回错误提示。</summary>
        public string? TryRenameLayer(EditorLayer l, string newName)
        {
            var c = ActiveCanvas;
            if (c == null || l == null) return "没有选中的图层";
            newName = newName?.Trim() ?? "";
            if (string.IsNullOrEmpty(newName)) return "图层名不能为空（已恢复原名）";
            if (string.Equals(l.Name, newName, StringComparison.Ordinal)) return null; // 没变 = 成功，不产生撤销点
            if (c.Layers.Any(x => x != l && string.Equals(x.Name, newName, StringComparison.Ordinal)))
                return $"图层名 {newName} 已存在 —— 图层名是 JSON 键，重复会报错（已恢复原名）";
            c.PushUndo(_cfg.UndoDepth);
            _log.LogInfo($"[图像编辑] 图层重命名 {l.Name} → {newName}（画布 {c.Name}）");
            l.Name = newName;
            StatusText = $"图层已重命名为 {newName}";
            RefreshUndoState();
            return null;
        }

        // ---------- 裁剪当前图层 ----------
        /// <summary>裁剪图层按钮：有选区 = 裁到选区（保留与图层的重叠部分）；无选区 = 去掉四周透明边。</summary>
        [RelayCommand]
        private void CropLayer()
        {
            if (SelRectPx != null) CropLayerToSelection();
            else TrimActiveLayer();
        }

        /// <summary>把当前图层裁剪到矩形选区（窗口双击也调这里）。成功返回 true。</summary>
        public bool CropLayerToSelection()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) { StatusText = "先在图层列表选中要裁剪的图层"; return false; }
            if (SelRectPx is not { } r) { StatusText = "先用矩形工具框选要保留的区域"; return false; }
            // 选区与图层求交集（两者都是画布坐标）
            int x0 = Math.Max(r.X, l.X), y0 = Math.Max(r.Y, l.Y);
            int x1 = Math.Min(r.X + r.Width, l.X + l.Width);
            int y1 = Math.Min(r.Y + r.Height, l.Y + l.Height);
            if (x1 - x0 < 1 || y1 - y0 < 1)
            {
                StatusText = "选区与当前图层没有重叠 — 选区框要套在图层内容上";
                return false;
            }
            c.PushUndo(_cfg.UndoDepth);
            using var src = new Mat(l.Bgra, new Rect(x0 - l.X, y0 - l.Y, x1 - x0, y1 - y0));
            var cropped = src.Clone();
            var nl = new EditorLayer(cropped, x0, y0, l.Name) { IsVisible = l.IsVisible };
            int idx = c.Layers.IndexOf(l);
            c.Layers[idx] = nl;
            c.ActiveLayer = nl;
            HookLayer(c, nl);
            l.Dispose();
            ClearSelection();
            StatusText = $"图层 {nl.Name} 已裁剪 → {cropped.Width}×{cropped.Height} @({x0},{y0})（Ctrl+Z 可撤销）";
            _log.LogInfo($"[图像编辑] 裁剪图层 {nl.Name} → {cropped.Width}×{cropped.Height} @({x0},{y0})，画布 {c.Name}");
            RefreshUndoState();
            RequestRefresh();
            return true;
        }

        /// <summary>去掉当前图层四周的透明边（裁到 alpha 包围盒）。</summary>
        private void TrimActiveLayer()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) { StatusText = "先在图层列表选中要裁剪的图层"; return; }
            using var alpha = new Mat();
            Cv2.ExtractChannel(l.Bgra, alpha, 3);
            var bb = Cv2.BoundingRect(alpha);
            if (bb.Width <= 0 || bb.Height <= 0) { StatusText = "这是完全透明的空白图层，没有可保留的内容"; return; }
            if (bb.Width == l.Width && bb.Height == l.Height) { StatusText = "图层四周没有透明边，不用裁"; return; }
            c.PushUndo(_cfg.UndoDepth);
            using var src = new Mat(l.Bgra, bb);
            var cropped = src.Clone();
            var nl = new EditorLayer(cropped, l.X + bb.X, l.Y + bb.Y, l.Name) { IsVisible = l.IsVisible };
            int idx = c.Layers.IndexOf(l);
            c.Layers[idx] = nl;
            c.ActiveLayer = nl;
            HookLayer(c, nl);
            l.Dispose();
            StatusText = $"图层 {nl.Name} 已去掉透明边 → {cropped.Width}×{cropped.Height}（Ctrl+Z 可撤销）";
            _log.LogInfo($"[图像编辑] 去透明边 {nl.Name} → {cropped.Width}×{cropped.Height}，画布 {c.Name}");
            RefreshUndoState();
            RequestRefresh();
        }

        // ---------- 一键排布 ----------
        /// <summary>从左上角开始逐个铺开（行满换行），互不重叠。只影响画布显示，不影响导出（导出会重新打包）。</summary>
        [RelayCommand]
        private void ArrangeLayers()
        {
            var c = ActiveCanvas;
            if (c == null) { StatusText = "请先切换到图集画布"; return; }
            if (c.Layers.Count == 0) return;
            c.PushUndo(_cfg.UndoDepth);
            int gap = Math.Clamp(_cfg.AtlasExportGap, 0, 100);
            int x = gap, y = gap, rowH = 0;
            foreach (var l in c.Layers) // 面板自上而下 = 排布先后
            {
                if (x + l.Width + gap > EditorCanvas.CanvasWidth && x > gap) // 行满 → 换行
                {
                    x = gap;
                    y += rowH + gap;
                    rowH = 0;
                }
                l.X = x;
                l.Y = y;
                x += l.Width + gap;
                rowH = Math.Max(rowH, l.Height);
            }
            int totalH = y + rowH + gap;
            StatusText = totalH > EditorCanvas.CanvasHeight
                ? $"已排布 {c.Layers.Count} 层（间距 {gap}）— 内容超出画布高度，超出部分预览看不见，导出不受影响"
                : $"已排布 {c.Layers.Count} 层（间距 {gap}，Ctrl+Z 可撤销）";
            _log.LogInfo($"[图像编辑] 一键排布：{c.Layers.Count} 层，间距 {gap}，占用高度 {totalH}");
            RefreshUndoState();
            RequestRefresh();
        }
    }
}
