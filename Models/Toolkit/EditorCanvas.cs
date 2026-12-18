using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using TrustSP.Helpers;

namespace TrustSP.Models.Toolkit
{
    /// <summary>编辑器图层：内容尺寸 BGRA + 画布摆放坐标。图层名 = 导出 JSON 的键（画布内唯一）。</summary>
    public sealed partial class EditorLayer : ObservableObject, IDisposable
    {
        /// <summary>图层像素（BGRA 4通道）。所有权归本对象，Dispose 时释放。</summary>
        public Mat Bgra { get; private set; }
        /// <summary>内容左上角在画布中的坐标（画布像素）。</summary>
        public int X { get; set; }
        public int Y { get; set; }
        public int Width => Bgra.Width;
        public int Height => Bgra.Height;

        [ObservableProperty] private string _name = "";
        [ObservableProperty] private bool _isVisible = true;
        [ObservableProperty] private BitmapSource? _thumbnail;

        public EditorLayer(Mat bgra, int x, int y, string name)
        {
            Bgra = bgra;            // 所有权移交
            X = x; Y = y;
            _name = name;
            UpdateThumbnail();
        }

        /// <summary>32px 缩略图。MatToBitmapSource 对 4 通道直通（已核实源码），内部 Freeze 可跨线程。</summary>
        public void UpdateThumbnail()
        {
            try
            {
                if (Bgra.Empty()) { Thumbnail = null; return; }
                double k = 32.0 / Math.Max(1, Math.Max(Bgra.Width, Bgra.Height));
                using var small = new Mat();
                Cv2.Resize(Bgra, small, new OpenCvSharp.Size(
                    Math.Max(1, (int)(Bgra.Width * k)), Math.Max(1, (int)(Bgra.Height * k))), 0, 0, InterpolationFlags.Area);
                Thumbnail = ImageHelper.MatToBitmapSource(small);
            }
            catch { Thumbnail = null; }
        }

        /// <summary>纯空白判定：alpha 全 0（导出时跳过）。</summary>
        public bool IsBlank()
        {
            try
            {
                using var alpha = new Mat();
                Cv2.ExtractChannel(Bgra, alpha, 3);
                return Cv2.CountNonZero(alpha) == 0;
            }
            catch { return false; }
        }

        /// <summary>深拷贝（撤销快照用）。</summary>
        public EditorLayer Clone() => new(Bgra.Clone(), X, Y, Name) { IsVisible = IsVisible };

        public void Dispose() => Bgra?.Dispose();
    }

    /// <summary>撤销条目：图层结构深拷贝快照（可反复 Undo/Redo，出队必 Dispose）。</summary>
    internal sealed class LayerSnapshot
    {
        public List<EditorLayer> Layers { get; }
        public int ActiveIndex { get; }          // -1 = 无选中
        /// <summary>快照占用的像素字节总数（内存预算淘汰用）。</summary>
        public long Bytes { get; private set; }

        public LayerSnapshot(IEnumerable<EditorLayer> layers, int activeIndex)
        {
            Layers = layers.Select(l => l.Clone()).ToList();
            ActiveIndex = activeIndex;
            Bytes = Layers.Sum(l => (long)l.Bgra.Total() * l.Bgra.ElemSize());
        }
        public void Dispose()
        {
            foreach (var l in Layers) l.Dispose();
            Layers.Clear();
            Bytes = 0;
        }
    }

    /// <summary>图集画布（TrustSP0~N，固定 1920×1080，带图层与独立撤销栈）。游戏画布不入此列表。</summary>
    public sealed partial class EditorCanvas : ObservableObject, IDisposable
    {
        public const int CanvasWidth = 1920;
        public const int CanvasHeight = 1080;

        [ObservableProperty] private string _name = "";
        [ObservableProperty] private bool _isActive;               // 画布标签选中态
        [ObservableProperty] private EditorLayer? _activeLayer;    // 当前选中图层

        public ObservableCollection<EditorLayer> Layers { get; } = new();
        /// <summary>视图状态：每画布独立记忆缩放（切走保存/切回恢复）。</summary>
        public double Scale { get; set; } = 1.0;
        /// <summary>自动命名递增计数器（永不回退，删除/隐藏不回收编号）。</summary>
        public int LayerCounter { get; set; }

        private readonly List<LayerSnapshot> _undo = new();
        private readonly List<LayerSnapshot> _redo = new();
        private long _undoBytes, _redoBytes;   // 两栈各自的像素字节合计（内存预算淘汰用）
        /// <summary>图集撤销内存预算 256MB（游戏画布是 512MB；图层快照是 4 通道全图深拷贝，更易膨胀）。</summary>
        private const long UndoByteBudget = 256L * 1024 * 1024;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        public EditorCanvas(string name) { _name = name; }

        private int ActiveIndex() => ActiveLayer == null ? -1 : Layers.IndexOf(ActiveLayer);

        /// <summary>结构变更前调用：快照当前图层列表（深度上限沿用撤销配置，另加内存预算淘汰）。</summary>
        public void PushUndo(int maxDepth)
        {
            var snap = new LayerSnapshot(Layers, ActiveIndex());
            _undo.Add(snap);
            _undoBytes += snap.Bytes;
            TrimUndo(maxDepth);
            ClearRedo();
        }

        /// <summary>深度封顶 + 内存预算淘汰：超限时从栈底淘汰最旧快照（至少保留 1 条）。</summary>
        private void TrimUndo(int maxDepth)
        {
            int cap = Math.Clamp(maxDepth, 1, 50);
            while (_undo.Count > cap || (_undo.Count > 1 && _undoBytes > UndoByteBudget))
            {
                var old = _undo[0];
                _undoBytes -= old.Bytes;
                old.Dispose();
                _undo.RemoveAt(0);
            }
        }

        private void TrimRedo()
        {
            while (_redo.Count > 1 && _redoBytes > UndoByteBudget)
            {
                var old = _redo[0];
                _redoBytes -= old.Bytes;
                old.Dispose();
                _redo.RemoveAt(0);
            }
        }

        public void Undo()
        {
            if (_undo.Count == 0) return;
            var cur = new LayerSnapshot(Layers, ActiveIndex());
            _redo.Add(cur);
            _redoBytes += cur.Bytes;
            TrimRedo();
            var snap = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
            _undoBytes -= snap.Bytes;
            ApplySnapshot(snap); snap.Dispose();
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;
            var cur = new LayerSnapshot(Layers, ActiveIndex());
            _undo.Add(cur);
            _undoBytes += cur.Bytes;
            TrimUndo(50); // 与 PushUndo 同样深度封顶；上限取配置允许的最大值
            var snap = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
            _redoBytes -= snap.Bytes;
            ApplySnapshot(snap); snap.Dispose();
        }

        private void ApplySnapshot(LayerSnapshot snap)
        {
            foreach (var l in Layers) l.Dispose();
            Layers.Clear();
            foreach (var l in snap.Layers) Layers.Add(l.Clone());
            ActiveLayer = snap.ActiveIndex >= 0 && snap.ActiveIndex < Layers.Count ? Layers[snap.ActiveIndex] : null;
        }

        public void ClearUndo() { foreach (var s in _undo) s.Dispose(); _undo.Clear(); _undoBytes = 0; }
        public void ClearRedo() { foreach (var s in _redo) s.Dispose(); _redo.Clear(); _redoBytes = 0; }

        public void Dispose()
        {
            ClearUndo(); ClearRedo();
            foreach (var l in Layers) l.Dispose();
            Layers.Clear();
        }
    }
}
