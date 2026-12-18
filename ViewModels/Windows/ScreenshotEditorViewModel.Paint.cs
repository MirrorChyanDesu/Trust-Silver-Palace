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
    /// <summary>图像编辑器 VM —— 吸管 / 画笔 / 油漆桶 + RGB 框联动与颜色表持久化。</summary>
    public partial class ScreenshotEditorViewModel
    {
        // ============ 模式工具 ============
        public void PickAt(int px, int py)
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null) return;
            var (r, g, b) = ScreenEditorOps.PickColor(_editMat, px, py);
            SetCurrentColor(r, g, b);
            StatusText = $"吸管:({px},{py}) → {RgbInput}";
        }

        /// <summary>选色器/吸管共用的当前颜色入口，同步色块、HEX 与右侧颜色表。</summary>
        public void SetCurrentColor(byte r, byte g, byte b)
        {
            string hex = $"{r:X2}{g:X2}{b:X2}";
            RgbInput = "#" + hex;
            RgbSwatch = new SolidColorBrush(Color.FromRgb(r, g, b));
            var item = Colors.FirstOrDefault(c => string.Equals(c.Hex, hex, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                item = new EditorColorItem(hex);
                Colors.Add(item);
            }
            SelectedColor = item;
            SaveColorsSoon();
            _log.LogDebug($"[图像编辑] 当前颜色: #{hex}");
        }

        /// <summary>设置背景色(删除选区时用它填充)。</summary>
        public void SetBackgroundColor(byte r, byte g, byte b)
        {
            string hex = $"{r:X2}{g:X2}{b:X2}";
            BackgroundRgbInput = "#" + hex;
            StatusText = $"背景色 #{hex}，删除选区时填充";
        }

        /// <summary>交换前景色/背景色(PS X 键同款)。</summary>
        [RelayCommand]
        private void SwapColors()
        {
            (RgbInput, BackgroundRgbInput) = (BackgroundRgbInput, RgbInput);
            StatusText = $"已交换：前景 {RgbInput} / 背景 {BackgroundRgbInput}";
        }

        private bool TryGetCurrentColor(out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            var hex = RgbInput.TrimStart('#');
            if (hex.Length != 6)
            {
                StatusText = "RGB 框格式无效(需 #RRGGBB)";
                return false;
            }
            try
            {
                r = Convert.ToByte(hex[..2], 16);
                g = Convert.ToByte(hex.Substring(2, 2), 16);
                b = Convert.ToByte(hex[4..], 16);
                return true;
            }
            catch (FormatException)
            {
                StatusText = "RGB 框格式无效(需 #RRGGBB)";
                return false;
            }
        }

        /// <summary>油漆桶:按当前颜色与容差填充连续区域。</summary>
        public void FillAt(int px, int py)
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null || !TryGetCurrentColor(out byte r, out byte g, out byte b)) return;
            // 先试填充，无效则不入栈（避免产生空撤销点）
            if (!ScreenEditorOps.FloodFill(_editMat, px, py, r, g, b, FillTolerance))
            {
                StatusText = "填充无效:点击处颜色与填充色相同";
                return;
            }
            PushUndo();
            RefreshImage();
            StatusText = $"油漆桶已填充 ({px},{py})，容差 {FillTolerance}";
            _log.LogDebug($"[图像编辑] 油漆桶: ({px},{py}), 颜色={RgbInput}, 容差={FillTolerance}");
        }

        /// <summary>画笔落笔:一笔只记录一次撤销。</summary>
        public void BeginBrushStroke(int px, int py)
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null || _brushStrokeActive || !TryGetCurrentColor(out byte r, out byte g, out byte b)) return;
            PushUndo();
            _brushStrokeActive = true;
            _lastBrushPoint = new OpenCvSharp.Point(px, py);
            ScreenEditorOps.DrawBrushSegment(_editMat, _mask, _lastBrushPoint, _lastBrushPoint, r, g, b, BrushWidth);
            RequestRefresh(); // 合并刷新(落笔即刷一次也无妨,40ms 内最多一次)
            _log.LogDebug($"[图像编辑] 画笔落笔: ({px},{py}), 宽度={BrushWidth}, 颜色={RgbInput}");
        }

        /// <summary>画笔拖动:改用合并刷新,避免每个 MouseMove 都重建位图卡死 UI。</summary>
        public void ContinueBrushStroke(int px, int py)
        {
            if (_editMat == null || !_brushStrokeActive || !TryGetCurrentColor(out byte r, out byte g, out byte b)) return;
            var current = new OpenCvSharp.Point(px, py);
            if (current == _lastBrushPoint) return;
            ScreenEditorOps.DrawBrushSegment(_editMat, _mask, _lastBrushPoint, current, r, g, b, BrushWidth);
            _lastBrushPoint = current;
            RequestRefresh();
        }

        public void EndBrushStroke()
        {
            if (!_brushStrokeActive) return;
            _brushStrokeActive = false;
            RefreshImage(); // 抬笔:立即刷出最终帧
            StatusText = $"画笔完成，宽度 {BrushWidth}px，颜色 {RgbInput}";
            _log.LogDebug($"[图像编辑] 画笔抬笔: 末点=({_lastBrushPoint.X},{_lastBrushPoint.Y})");
        }

        // ============ RGB 框 / 颜色表持久化 ============
        partial void OnRgbInputChanged(string value)
        {
            var hex = value.TrimStart('#');
            if (hex.Length == 6)
            {
                try
                {
                    RgbSwatch = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
                }
                catch { }
            }
        }

        partial void OnBackgroundRgbInputChanged(string value)
        {
            var hex = value.TrimStart('#');
            if (hex.Length == 6)
            {
                try
                {
                    BackgroundSwatch = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
                }
                catch { }
            }
        }

        private void SaveColorsSoon()
        {
            if (_colorsDebounce == null)
            {
                _colorsDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _colorsDebounce.Tick += (_, _) => { _colorsDebounce.Stop(); SaveColorsNow(); };
            }
            _colorsDebounce.Stop();
            _colorsDebounce.Start();
        }

        private void SaveColorsNow() => _configService.Update(c => { c.DevTools.EditorColors = Colors.Select(x => x.Hex).ToList(); });
    }
}
