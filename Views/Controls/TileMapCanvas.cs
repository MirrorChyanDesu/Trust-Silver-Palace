using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrustSP.Views.Controls
{
    /// <summary>
    /// 虚拟瓦片地图画布：按 ScrollViewer 视口只加载可见的 512² 瓦片，
    /// 避免 26112² 整图 ~2.7GB 解码。瓦片命名 tile_row_col.png，
    /// 与地图原图像素严格 1:1 对应（col×512, row×512）。
    /// </summary>
    public sealed class TileMapCanvas : Canvas
    {
        public const int TileSize = 512;
        public const int DefaultGridCount = 51; // 主城 51×51=26112；4N/银行由窗口 VM 切图时设 GridCount

        private readonly Dictionary<(int col, int row), System.Windows.Controls.Image> _loaded = new();
        private readonly HashSet<(int col, int row)> _pending = new();
        private readonly SemaphoreSlim _throttle = new(4);
        private int _generation;
        private (int c0, int c1, int r0, int r1) _range;

        /// <summary>切瓦片目录时清空已加载瓦片，避免残留上一张图的瓦片。</summary>
        public static readonly DependencyProperty TileDirectoryProperty = DependencyProperty.Register(
            nameof(TileDirectory), typeof(string), typeof(TileMapCanvas),
            new PropertyMetadata(null, OnTileDirectoryChanged));
        public string TileDirectory
        {
            get => (string)GetValue(TileDirectoryProperty);
            set => SetValue(TileDirectoryProperty, value);
        }

        private static void OnTileDirectoryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is string) ((TileMapCanvas)d).ClearAll();
        }

        /// <summary>网格数（每行/每列瓦片数）。主城 51、4N 10/15、银行 10；默认 51 保持现有行为。</summary>
        public static readonly DependencyProperty GridCountProperty = DependencyProperty.Register(
            nameof(GridCount), typeof(int), typeof(TileMapCanvas),
            new PropertyMetadata(DefaultGridCount, OnGridChanged));
        public int GridCount
        {
            get => (int)GetValue(GridCountProperty);
            set => SetValue(GridCountProperty, value);
        }

        /// <summary>画布像素边长 = GridCount × TileSize（只读，随 GridCount 变）。</summary>
        public double MapSize => GridCount * TileSize;

        private static void OnGridChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((TileMapCanvas)d).ClearAll();
        }

        public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
            nameof(IsActive), typeof(bool), typeof(TileMapCanvas),
            new PropertyMetadata(false, OnIsActiveChanged));
        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (TileMapCanvas)d;
            if (!(bool)e.NewValue) c.ClearAll();
        }

        /// <summary>
        /// 由 ScrollViewer 的滚动/尺寸变化驱动，只保留视口内（含 1 圈缓冲）的瓦片。
        /// </summary>
        public void UpdateViewport(double offsetX, double offsetY, double viewportW, double viewportH)
        {
            if (!IsActive || string.IsNullOrEmpty(TileDirectory)) return;
            if (viewportW <= 0 || viewportH <= 0) return;

            int c0 = Math.Max(0, (int)Math.Floor(offsetX / TileSize) - 1);
            int c1 = Math.Min(GridCount - 1, (int)Math.Floor((offsetX + viewportW) / TileSize) + 1);
            int r0 = Math.Max(0, (int)Math.Floor(offsetY / TileSize) - 1);
            int r1 = Math.Min(GridCount - 1, (int)Math.Floor((offsetY + viewportH) / TileSize) + 1);
            if (c0 > c1 || r0 > r1) return;

            // 范围没变就不重复调度（滚动每帧都触发，这个判断很关键）
            if (c0 == _range.c0 && c1 == _range.c1 && r0 == _range.r0 && r1 == _range.r1) return;
            _range = (c0, c1, r0, r1);
            int gen = ++_generation;

            // 卸载离开视口的瓦片
            var toRemove = new List<(int col, int row)>();
            foreach (var key in _loaded.Keys)
                if (key.col < c0 || key.col > c1 || key.row < r0 || key.row > r1)
                    toRemove.Add(key);
            foreach (var key in toRemove)
            {
                var img = _loaded[key];
                _loaded.Remove(key);
                Children.Remove(img);
            }

            // 加载缺失瓦片
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    var key = (c, r);
                    if (_loaded.ContainsKey(key) || _pending.Contains(key)) continue;
                    _pending.Add(key);
                    _ = LoadTileAsync(key, gen);
                }
        }

        private async Task LoadTileAsync((int col, int row) key, int gen)
        {
            await _throttle.WaitAsync();
            try
            {
                string path = Path.Combine(TileDirectory, $"tile_{key.row}_{key.col}.png");
                if (!File.Exists(path)) return;

                BitmapImage bmp = await Task.Run(() =>
                {
                    var b = new BitmapImage();
                    b.BeginInit();
                    b.UriSource = new Uri(path, UriKind.Absolute);
                    b.CacheOption = BitmapCacheOption.OnLoad;
                    b.EndInit();
                    b.Freeze();
                    return b;
                });

                if (gen != _generation) return; // 滚动太快，丢弃过期结果

                var img = new System.Windows.Controls.Image
                {
                    Source = bmp,
                    Width = TileSize,
                    Height = TileSize,
                    Stretch = Stretch.None,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(img, key.col * TileSize);
                Canvas.SetTop(img, key.row * TileSize);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (gen != _generation) return;
                    Children.Add(img);
                    _loaded[key] = img;
                });
            }
            catch
            {
                // 单张瓦片解码失败就跳过，不影响整体
            }
            finally
            {
                _pending.Remove(key);
                _throttle.Release();
            }
        }

        public void ClearAll()
        {
            _generation++;
            Children.Clear();
            _loaded.Clear();
            _pending.Clear();
            _range = (-1, -1, -1, -1);
        }
    }
}
