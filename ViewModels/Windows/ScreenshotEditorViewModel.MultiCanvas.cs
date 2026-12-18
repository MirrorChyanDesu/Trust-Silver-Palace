using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Helpers.Presentation;
using TrustSP.Models.Toolkit;
using Rect = OpenCvSharp.Rect;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 图像编辑器 VM —— 多画布 + 图层 + 图集导出（FEAT-001~006）。
    /// 画布管理 / 命名引擎 / 图层增删改排序 / 拖动图层 / 复制到画布 / 导入图片为图层 / 合成显示 / 导出 PNG+JSON。
    /// </summary>
    public partial class ScreenshotEditorViewModel
    {
        private const int MaxCanvasCount = 20;
        private const int MaxLayerCount = 50;

        /// <summary>图集导出根目录：UserData\DeveloperTools\DeveloperTools_Atlas（每个画布一个子文件夹，消费方按文件夹加载）。
        /// UserData 根与截图目录同一解析（向上找项目根），Debug 下不会和截图分落到两个 UserData。</summary>
        public static readonly string AtlasRootDir =
            Path.Combine(DevToolsWindowViewModel.FindUserDataRoot(), "DeveloperTools", "DeveloperTools_Atlas");

        /// <summary>图集画布列表（游戏画布不在其中，由固定标签代表）。</summary>
        public ObservableCollection<EditorCanvas> AtlasCanvases { get; } = new();

        /// <summary>当前激活的图集画布；null = 游戏画布。</summary>
        [ObservableProperty] private EditorCanvas? _activeCanvas;

        public bool IsAtlasCanvas => ActiveCanvas != null;
        public bool IsGameCanvas => ActiveCanvas == null;

        private int _canvasCounter;                    // 画布命名递增计数器（永不回退）
        private double _gameScale = 1.0;               // 游戏画布缩放记忆
        private (int, int)? _moveGrab;                 // 拖动图层：抓取点相对图层左上角偏移
        private bool _moveUndoPushed;                  // 拖动首个位移才入撤销栈
        public bool IsMovingLayer => _moveGrab != null;

        partial void OnActiveCanvasChanged(EditorCanvas? value)
        {
            OnPropertyChanged(nameof(IsGameCanvas));
            OnPropertyChanged(nameof(IsAtlasCanvas));
        }

        // ---------- 命名引擎（FEAT-006） ----------
        private string NextCanvasName()
        {
            string name; int n = _canvasCounter;
            do { name = $"TrustSP{n}"; n++; }
            while (AtlasCanvases.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)));
            _canvasCounter = n;
            return name;
        }

        private string NextLayerName(EditorCanvas c)
        {
            string name; int n = c.LayerCounter;
            do { name = $"TrustSP{n}"; n++; }
            while (c.Layers.Any(l => string.Equals(l.Name, name, StringComparison.Ordinal))); // 防手动改名撞号
            c.LayerCounter = n;
            return name;
        }

        /// <summary>Windows 保留设备名（不区分大小写；系统会自动忽略尾随的点/空格，比较前先剥掉）。</summary>
        private static readonly HashSet<string> ReservedCanvasNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>画布名将作为导出文件夹名：禁空、禁非法字符、禁 Windows 保留名、全局唯一（不区分大小写——Windows 目录不区分）。</summary>
        private string? ValidateCanvasName(string name, EditorCanvas self)
        {
            if (string.IsNullOrWhiteSpace(name)) return "画布名不能为空";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "画布名含非法字符（将作为导出文件夹名）";
            if (ReservedCanvasNames.Contains(name.TrimEnd('.', ' ')))
                return $"画布名 {name} 是 Windows 保留名（CON/PRN/AUX/NUL/COM1-9/LPT1-9），不能用作文件夹名";
            if (AtlasCanvases.Any(c => c != self && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                return $"画布名 {name} 已存在（Windows 文件夹不区分大小写）";
            return null;
        }

        // ---------- 画布管理（FEAT-002） ----------
        [RelayCommand]
        private void NewCanvas()
        {
            if (AtlasCanvases.Count >= MaxCanvasCount)
            {
                StatusText = $"画布数量已达上限 {MaxCanvasCount}";
                _log.LogWarning($"[图像编辑] 新建画布被拒：已达上限 {MaxCanvasCount}");
                return;
            }
            var c = new EditorCanvas(NextCanvasName());
            var blank = new Mat(EditorCanvas.CanvasHeight, EditorCanvas.CanvasWidth, MatType.CV_8UC4, Scalar.All(0));
            var layer = new EditorLayer(blank, 0, 0, NextLayerName(c)); // 透明空白层（导出自动跳过）
            c.Layers.Add(layer);
            c.ActiveLayer = layer;
            HookLayer(c, layer);
            AtlasCanvases.Add(c);
            _log.LogInfo($"[图像编辑] 新建画布 {c.Name}（1920×1080，空白图层 {layer.Name}），画布总数 {AtlasCanvases.Count}");
            SwitchCanvas(c);
        }

        [RelayCommand]
        private void SwitchCanvas(EditorCanvas? target)
        {
            if (ReferenceEquals(target, ActiveCanvas)) return;
            if (ActiveCanvas == null) _gameScale = Scale;
            else
            {
                ActiveCanvas.Scale = Scale;
                ActiveCanvas.IsActive = false;
            }
            ActiveCanvas = target;
            if (target != null)
            {
                target.IsActive = true;
                Scale = target.Scale;
            }
            else Scale = _gameScale;
            foreach (var c in AtlasCanvases) c.IsActive = ReferenceEquals(c, target);
            ClearSelection();
            RefreshUndoState();
            RefreshImage();
            StatusText = target == null ? "已切换到游戏画布" : $"已切换到画布 {target.Name}（图层 {target.Layers.Count} 个）";
            _log.LogInfo($"[图像编辑] 切换画布 → {(target == null ? "游戏画布" : target.Name)}");
        }

        [RelayCommand]
        private void RenameCanvas(EditorCanvas? c)
        {
            c ??= ActiveCanvas;
            if (c == null) return;
            var input = TrustSP.Views.Windows.RenameDialog.Show($"重命名画布「{c.Name}」", c.Name);
            if (input == null) return;
            var err = ValidateCanvasName(input, c);
            if (err != null)
            {
                StatusText = err;
                _log.LogWarning($"[图像编辑] 画布重命名被拒：{err}");
                return;
            }
            _log.LogInfo($"[图像编辑] 画布重命名 {c.Name} → {input}");
            c.Name = input;
            StatusText = $"画布已重命名为 {input}（导出文件名随画布名）";
        }

        [RelayCommand]
        private async Task CloseCanvas(EditorCanvas? c)
        {
            c ??= ActiveCanvas;
            if (c == null) return;
            var ok = await UiMessageBox.ConfirmAsync("关闭画布",
                $"关闭画布「{c.Name}」？\n该画布的 {c.Layers.Count} 个图层将被删除（建议先「导出图集」）。", "关闭");
            if (!ok) return;
            bool wasActive = ReferenceEquals(c, ActiveCanvas);
            string name = c.Name; int layerCount = c.Layers.Count;
            AtlasCanvases.Remove(c);
            c.Dispose();
            _log.LogInfo($"[图像编辑] 关闭画布 {name}，释放 {layerCount} 个图层");
            if (wasActive) SwitchCanvas(null);
        }

        // ---------- 图层操作（FEAT-003） ----------
        private void HookLayer(EditorCanvas c, EditorLayer l)
        {
            l.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(EditorLayer.IsVisible)) return;
                _log.LogDebug($"[图像编辑] 图层 {l.Name} {(l.IsVisible ? "显示" : "隐藏")}（画布 {c.Name}）");
                RequestRefresh();
            };
        }

        private void HookAllLayers(EditorCanvas c)
        {
            foreach (var l in c.Layers) HookLayer(c, l);
        }

        [RelayCommand]
        private void NewLayer()
        {
            var c = ActiveCanvas;
            if (c == null) { StatusText = "请先切换到图集画布"; return; }
            if (c.Layers.Count >= MaxLayerCount)
            {
                StatusText = $"图层数已达上限 {MaxLayerCount}";
                _log.LogWarning($"[图像编辑] 新建图层被拒：画布 {c.Name} 已满");
                return;
            }
            c.PushUndo(_cfg.UndoDepth);
            var mat = new Mat(EditorCanvas.CanvasHeight, EditorCanvas.CanvasWidth, MatType.CV_8UC4, Scalar.All(0));
            var layer = new EditorLayer(mat, 0, 0, NextLayerName(c));
            c.Layers.Insert(0, layer); // 置顶 = 列表最上 = 导出第一个
            c.ActiveLayer = layer;
            HookLayer(c, layer);
            StatusText = $"已新建空白图层 {layer.Name}（导出时空白图层自动跳过）";
            _log.LogInfo($"[图像编辑] 新建图层 {layer.Name} → 画布 {c.Name}，当前 {c.Layers.Count} 层");
            RefreshUndoState();
            RequestRefresh();
        }

        [RelayCommand]
        private void DeleteLayer()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) { StatusText = "先在图层列表选中一个图层"; return; }
            c.PushUndo(_cfg.UndoDepth);
            string name = l.Name;
            c.Layers.Remove(l);
            l.Dispose();
            if (c.Layers.Count == 0) // 删空 → 自动补透明空白层
            {
                var blank = new Mat(EditorCanvas.CanvasHeight, EditorCanvas.CanvasWidth, MatType.CV_8UC4, Scalar.All(0));
                var nl = new EditorLayer(blank, 0, 0, NextLayerName(c));
                c.Layers.Insert(0, nl);
                c.ActiveLayer = nl;
                HookLayer(c, nl);
                _log.LogInfo($"[图像编辑] 画布 {c.Name} 已删空，自动补空白图层 {nl.Name}");
            }
            else c.ActiveLayer = c.Layers.FirstOrDefault();
            StatusText = $"已删除图层 {name}（Ctrl+Z 可撤销）";
            _log.LogInfo($"[图像编辑] 删除图层 {name} → 画布 {c.Name}，剩余 {c.Layers.Count} 层");
            RefreshUndoState();
            RequestRefresh();
        }

        [RelayCommand]
        private void RenameLayer()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) { StatusText = "先在图层列表选中一个图层"; return; }
            var input = TrustSP.Views.Windows.RenameDialog.Show($"重命名图层「{l.Name}」", l.Name);
            if (input == null) return;
            if (c.Layers.Any(x => x != l && string.Equals(x.Name, input, StringComparison.Ordinal)))
            {
                StatusText = $"图层名 {input} 已存在 —— 图层名是 JSON 键，重复会报错";
                _log.LogWarning($"[图像编辑] 图层重命名被拒：{input} 重复");
                return;
            }
            c.PushUndo(_cfg.UndoDepth);
            _log.LogInfo($"[图像编辑] 图层重命名 {l.Name} → {input}（画布 {c.Name}）");
            l.Name = input;
            StatusText = $"图层已重命名为 {input}";
            RefreshUndoState();
        }

        [RelayCommand]
        private void LayerUp()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) return;
            int i = c.Layers.IndexOf(l);
            if (i <= 0) return;
            c.PushUndo(_cfg.UndoDepth);
            c.Layers.Move(i, i - 1);
            _log.LogInfo($"[图像编辑] 图层 {l.Name} 上移（影响导出顺序与叠放）");
            RefreshUndoState();
            RequestRefresh();
        }

        [RelayCommand]
        private void LayerDown()
        {
            var c = ActiveCanvas;
            var l = c?.ActiveLayer;
            if (c == null || l == null) return;
            int i = c.Layers.IndexOf(l);
            if (i < 0 || i >= c.Layers.Count - 1) return;
            c.PushUndo(_cfg.UndoDepth);
            c.Layers.Move(i, i + 1);
            _log.LogInfo($"[图像编辑] 图层 {l.Name} 下移");
            RefreshUndoState();
            RequestRefresh();
        }

        // ---------- 移动工具拖动图层 ----------
        public bool BeginMoveLayer(int px, int py)
        {
            var c = ActiveCanvas;
            if (c == null) return false;
            for (int i = 0; i < c.Layers.Count; i++) // 自上而下命中（上层优先）
            {
                var l = c.Layers[i];
                if (!l.IsVisible) continue;
                if (px < l.X || py < l.Y || px >= l.X + l.Width || py >= l.Y + l.Height) continue;
                if (l.Bgra.At<Vec4b>(py - l.Y, px - l.X).Item3 == 0) continue; // 透明像素穿透
                c.ActiveLayer = l;
                _moveGrab = (px - l.X, py - l.Y);
                _moveUndoPushed = false;
                _log.LogDebug($"[图像编辑] 抓取图层 {l.Name} @({px},{py})");
                return true;
            }
            return false;
        }

        public void MoveActiveLayerTo(int px, int py)
        {
            var l = ActiveCanvas?.ActiveLayer;
            if (l == null || _moveGrab == null) return;
            if (!_moveUndoPushed)
            {
                ActiveCanvas!.PushUndo(_cfg.UndoDepth);
                _moveUndoPushed = true;
            }
            l.X = px - _moveGrab.Value.Item1;
            l.Y = py - _moveGrab.Value.Item2;
            RequestRefresh();
        }

        public void EndMoveLayer()
        {
            if (ActiveCanvas?.ActiveLayer is { } l)
            {
                StatusText = $"图层 {l.Name} → 画布坐标 ({l.X},{l.Y})";
                _log.LogInfo($"[图像编辑] 图层 {l.Name} 移动完成 → ({l.X},{l.Y})");
            }
            _moveGrab = null;
            RefreshUndoState();
        }

        // ---------- 复制游戏画布 → 图集画布（FEAT-005） ----------
        [RelayCommand]
        private void CopyToCanvas(EditorCanvas? target)
        {
            if (_editMat == null) { StatusText = "游戏画布没有内容"; return; }
            if (target == null) // 未指定目标 = 新建画布并复制
            {
                if (AtlasCanvases.Count >= MaxCanvasCount) { StatusText = $"画布数量已达上限 {MaxCanvasCount}"; return; }
                target = new EditorCanvas(NextCanvasName());
                AtlasCanvases.Add(target);
                _log.LogInfo($"[图像编辑] 复制到画布：自动新建画布 {target.Name}");
            }
            if (target.Layers.Count >= MaxLayerCount)
            {
                StatusText = $"画布 {target.Name} 图层已达上限";
                _log.LogWarning($"[图像编辑] 复制被拒：{target.Name} 图层已满");
                return;
            }
            var mat = BuildCopySourceBgra();
            var layer = new EditorLayer(mat,
                (EditorCanvas.CanvasWidth - mat.Width) / 2, (EditorCanvas.CanvasHeight - mat.Height) / 2,
                NextLayerName(target));
            target.PushUndo(_cfg.UndoDepth);
            target.Layers.Insert(0, layer);
            target.ActiveLayer = layer;
            HookLayer(target, layer);
            StatusText = $"已复制到画布 {target.Name} → 新图层 {layer.Name}（{mat.Width}×{mat.Height}）";
            _log.LogInfo($"[图像编辑] 复制游戏画布 → {target.Name}/{layer.Name}，{mat.Width}×{mat.Height}，" +
                         $"来源={(HasSelection ? "选区内容" : "整图编辑结果")}，现有 {target.Layers.Count} 层");
            if (IsAtlasCanvas && ReferenceEquals(target, ActiveCanvas)) RequestRefresh();
        }

        /// <summary>复制源 = 最终编辑效果（与「另存为」同一合成管线）；有选区只留选区内容；裁到 alpha 包围盒。</summary>
        private Mat BuildCopySourceBgra()
        {
            var bgra = ComposeBgraWithAlpha();
            try
            {
                if (HasSelection)
                {
                    using var keep = BuildKeepMask(_editMat!.Size());
                    using var alpha = new Mat();
                    Cv2.ExtractChannel(bgra, alpha, 3);
                    Cv2.BitwiseAnd(alpha, keep, alpha);
                    Cv2.InsertChannel(alpha, bgra, 3);
                }
                using var a2 = new Mat();
                Cv2.ExtractChannel(bgra, a2, 3);
                var rect = Cv2.BoundingRect(a2);
                if (rect.Width <= 0 || rect.Height <= 0) return bgra;
                var cropped = new Mat(bgra, rect).Clone();
                bgra.Dispose();
                return cropped;
            }
            catch { return bgra; }
        }

        // ---------- 导入图片为图层（图集画布上「载入图片」入口） ----------
        [RelayCommand]
        private void ImportImageToLayer()
        {
            var c = ActiveCanvas;
            if (c == null) { StatusText = "请先切换到图集画布"; return; }
            var path = _fileDialogs.PickOpenFile("图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp", "");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var raw = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Unchanged);
                if (raw.Empty())
                {
                    raw.Dispose();
                    StatusText = "图片解码失败";
                    _log.LogWarning($"[图像编辑] 导入解码失败: {path}");
                    return;
                }
                Mat bgra;
                if (raw.Channels() == 1)
                {
                    bgra = new Mat();
                    Cv2.CvtColor(raw, bgra, ColorConversionCodes.GRAY2BGRA);
                    raw.Dispose();
                }
                else if (raw.Channels() == 3)
                {
                    bgra = new Mat();
                    Cv2.CvtColor(raw, bgra, ColorConversionCodes.BGR2BGRA);
                    raw.Dispose();
                }
                else bgra = raw;
                if (c.Layers.Count >= MaxLayerCount)
                {
                    bgra.Dispose();
                    StatusText = $"图层数已达上限 {MaxLayerCount}";
                    return;
                }
                c.PushUndo(_cfg.UndoDepth);
                var layer = new EditorLayer(bgra,
                    (EditorCanvas.CanvasWidth - bgra.Width) / 2, (EditorCanvas.CanvasHeight - bgra.Height) / 2,
                    NextLayerName(c));
                c.Layers.Insert(0, layer);
                c.ActiveLayer = layer;
                HookLayer(c, layer);
                StatusText = $"已导入 {Path.GetFileName(path)} → 图层 {layer.Name}";
                _log.LogInfo($"[图像编辑] 导入图片为图层：{path} → {layer.Name}（{bgra.Width}×{bgra.Height}）→ 画布 {c.Name}");
                RefreshUndoState();
                RequestRefresh();
            }
            catch (Exception ex)
            {
                StatusText = $"导入失败: {ex.Message}";
                _log.LogError($"[图像编辑] 导入图层失败: {path} — {ex.Message}");
            }
        }

        // ---------- 图集合成显示 ----------
        /// <summary>列表末尾=最底层先画；超出画布部分裁掉（仅显示，导出按完整内容）。</summary>
        private Mat ComposeAtlasBgra(EditorCanvas c)
        {
            var canvas = new Mat(EditorCanvas.CanvasHeight, EditorCanvas.CanvasWidth, MatType.CV_8UC4, Scalar.All(0));
            for (int i = c.Layers.Count - 1; i >= 0; i--)
            {
                var l = c.Layers[i];
                if (!l.IsVisible || l.Bgra.Empty()) continue;
                int x0 = Math.Max(0, l.X), y0 = Math.Max(0, l.Y);
                int x1 = Math.Min(EditorCanvas.CanvasWidth, l.X + l.Width);
                int y1 = Math.Min(EditorCanvas.CanvasHeight, l.Y + l.Height);
                if (x1 <= x0 || y1 <= y0) continue;
                var srcRect = new Rect(x0 - l.X, y0 - l.Y, x1 - x0, y1 - y0);
                using var alpha = new Mat();
                Cv2.ExtractChannel(l.Bgra, alpha, 3);
                using var roi = new Mat(l.Bgra, srcRect);
                using var aroi = new Mat(alpha, srcRect);
                using var dst = new Mat(canvas, new Rect(x0, y0, x1 - x0, y1 - y0));
                roi.CopyTo(dst, aroi);
            }
            return canvas;
        }

        // ---------- 图集导出（FEAT-001/004） ----------
        [RelayCommand]
        private async Task ExportAtlas()
        {
            var c = ActiveCanvas;
            if (c == null) { StatusText = "请先切换到图集画布"; return; }
            var hidden = c.Layers.Where(l => !l.IsVisible).ToList();
            var blank = c.Layers.Where(l => l.IsVisible && l.IsBlank()).ToList();
            var exportList = c.Layers.Where(l => l.IsVisible && !blank.Contains(l)).ToList();
            if (exportList.Count == 0)
            {
                StatusText = "没有可导出的图层（全部为隐藏/空白）";
                _log.LogWarning($"[图像编辑] 导出中止：{c.Name} 无有效图层（隐藏 {hidden.Count}，空白 {blank.Count}）");
                return;
            }
            var nameErr = ValidateCanvasName(c.Name, c);
            if (nameErr != null)
            {
                StatusText = $"无法导出：{nameErr}";
                _log.LogWarning($"[图像编辑] 导出被拒：{nameErr}");
                return;
            }
            if (hidden.Count > 0 || blank.Count > 0) // 规格：弹窗列出被跳过的图层
            {
                string msg = "以下图层不会被记录进 JSON 和图集：\n\n";
                if (hidden.Count > 0) msg += $"· 隐藏图层（{hidden.Count}）：{string.Join("、", hidden.Select(l => l.Name))}\n";
                if (blank.Count > 0) msg += $"· 空白图层（{blank.Count}）：{string.Join("、", blank.Select(l => l.Name))}\n";
                msg += "\n继续导出吗？";
                _log.LogWarning($"[图像编辑] 导出跳过：隐藏[{string.Join(",", hidden.Select(l => l.Name))}] 空白[{string.Join(",", blank.Select(l => l.Name))}]");
                if (!await UiMessageBox.ConfirmAsync("导出图集", msg, "继续导出"))
                {
                    StatusText = "已取消导出";
                    return;
                }
            }
            if (exportList.All(l => Regex.IsMatch(l.Name, @"^TrustSP\d+$")))
            {
                // 消费方按「尾部数字归组」→ 默认名全导出会全部并进同一个模板组「TrustSP」
                if (!await UiMessageBox.ConfirmAsync("导出图集",
                        "所有图层仍是默认名（TrustSP0~N）。\n消费方按尾部数字归组，它们会全部并进同一个模板组。\n\n建议先重命名图层。仍要导出吗？", "仍要导出"))
                {
                    StatusText = "已取消导出（请先重命名图层）";
                    return;
                }
            }

            //   导出位置固定：UserData\DeveloperTools\DeveloperTools_Atlas\画布名\；导出前把完整路径亮给用户确认
            string dir = Path.Combine(AtlasRootDir, c.Name);
            if (!await UiMessageBox.ConfirmAsync("导出图集",
                    $"将导出 {exportList.Count} 个模板到：\n\n{dir}\n\n（同名文件会被覆盖）", "导出"))
            {
                StatusText = "已取消导出";
                return;
            }

            try
            {
                int gap = Math.Clamp(_cfg.AtlasExportGap, 0, 100); // 间距默认 10，可配置
                int atlasW = exportList.Max(l => l.Width);
                int atlasH = exportList.Sum(l => l.Height) + gap * (exportList.Count - 1);
                using var atlas = new Mat(atlasH, atlasW, MatType.CV_8UC4, Scalar.All(0)); // 透明底
                var frames = new List<(string Name, int X, int Y, int W, int H)>();
                int cy = 0;
                foreach (var l in exportList) // 面板自上而下 = 打包序 = JSON 键序
                {
                    using (var roi = atlas[new Rect(0, cy, l.Width, l.Height)]) // 索引器返回 Mat 视图，必须 Dispose
                        l.Bgra.CopyTo(roi);
                    frames.Add((l.Name, 0, cy, l.Width, l.Height));
                    _log.LogDebug($"[图像编辑] 导出帧 {l.Name}: x=0, y={cy}, w={l.Width}, h={l.Height}");
                    cy += l.Height + gap;
                }
                Directory.CreateDirectory(dir);
                string png = Path.Combine(dir, c.Name + ".png");
                string json = Path.Combine(dir, c.Name + ".json");
                if (!Cv2.ImWrite(png, atlas)) // 返回值=false = 编码/写盘失败，不能继续写 JSON 假报成功
                {
                    StatusText = $"导出失败：无法写入 {png}（磁盘满/路径不可写/编码器缺失）";
                    _log.LogError($"[图像编辑] 导出图集失败：Cv2.ImWrite 返回 false → {png}");
                    return;
                }
                WriteAtlasJson(json, frames);
                StatusText = $"已导出 {frames.Count} 个模板 → {dir}（图集 {atlasW}×{atlasH}）";
                _log.LogInfo($"[图像编辑] 导出图集完成：{png}（{new FileInfo(png).Length / 1024}KB）+ {json}，{frames.Count} 帧，{atlasW}×{atlasH}");
            }
            catch (Exception ex)
            {
                StatusText = $"导出失败：{ex.Message}";
                _log.LogError($"[图像编辑] 导出图集失败：{ex}");
            }
        }

        /// <summary>顶层键=面板序（插入序），帧内键序固定 x→y→w→h→ox→oy→points。</summary>
        private static void WriteAtlasJson(string path, List<(string Name, int X, int Y, int W, int H)> frames)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            foreach (var f in frames)
            {
                w.WriteStartObject(f.Name);
                w.WriteNumber("x", f.X); w.WriteNumber("y", f.Y);
                w.WriteNumber("w", f.W); w.WriteNumber("h", f.H);
                w.WriteNumber("ox", 0); w.WriteNumber("oy", 0);      // v1 恒 0，不裁透明边
                w.WriteStartObject("points"); w.WriteEndObject();   // v1 恒 {}
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }

        private void RefreshUndoState()
        {
            if (IsAtlasCanvas && ActiveCanvas != null)
            {
                CanUndo = ActiveCanvas.CanUndo;
                CanRedo = ActiveCanvas.CanRedo;
            }
            else
            {
                CanUndo = _undoStack.Count > 0;
                CanRedo = _redoStack.Count > 0;
            }
        }
    }
}
