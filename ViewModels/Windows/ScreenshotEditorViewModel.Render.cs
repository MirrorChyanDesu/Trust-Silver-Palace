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
    /// <summary>图像编辑器 VM —— 渲染：合成（游戏画布 / 图集画布）/ 刷新 / 悬停放大镜。</summary>
    public partial class ScreenshotEditorViewModel
    {
        // ============ 渲染(含透明通道) ============
        private void RefreshImage()
        {
            _refreshTimer?.Stop();
            _refreshPending = false;
            Mat bgra;
            if (IsAtlasCanvas && ActiveCanvas != null)
                bgra = ComposeAtlasBgra(ActiveCanvas); //   图集画布:合成所有可见图层
            else
            {
                if (_editMat == null || _editMat.Empty()) { EditorImage = null; _wb = null; return; }
                bgra = ComposeBgraWithAlpha(); // 游戏画布:原逻辑
            }
            using (bgra)
            {
                int w = bgra.Width, h = bgra.Height;
                if (w <= 0 || h <= 0) { EditorImage = null; _wb = null; return; }
                bool needNewBit = _wb == null || _wb.PixelWidth != w || _wb.PixelHeight != h;
                if (needNewBit) _wb = new WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                int stride = w * 4;
                int need = stride * h;
                var buf = _pixelBuffer;
                if (buf == null || buf.Length != need)
                {
                    buf = new byte[need];
                    _pixelBuffer = buf;
                }
                if (bgra.IsContinuous())
                {
                    Marshal.Copy(bgra.Data, buf, 0, need);
                }
                else
                {
                    using var cont = bgra.Clone();
                    Marshal.Copy(cont.Data, buf, 0, need);
                }
                _wb?.WritePixels(new Int32Rect(0, 0, w, h), buf, stride, 0);
                if (needNewBit || !ReferenceEquals(EditorImage, _wb))
                {
                    EditorImage = _wb;
                }
                CanvasImageUpdated?.Invoke();
            }
        }

        /// <summary>合并刷新：最多每 40ms 刷一次(连续撤销、画笔拖动等高频调用场景)。</summary>
        private void RequestRefresh()
        {
            if (!IsAtlasCanvas && _editMat == null)
            {
                RefreshImage();
                return;
            }
            //   图集画布无 _editMat 也要刷
            _refreshPending = true;
            if (_refreshTimer == null)
            {
                _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _refreshTimer.Tick += (_, _) =>
                {
                    if (!_refreshPending)
                    {
                        _refreshTimer!.Stop();
                        return;
                    }
                    RefreshImage();
                };
            }
            if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
        }

        private Mat ComposeBgraWithAlpha()
        {
            var dst = new Mat();
            Cv2.CvtColor(_editMat!, dst, ColorConversionCodes.BGR2BGRA);
            if (_mask != null && !_mask.Empty() && _mask.Width == _editMat!.Width && _mask.Height == _editMat.Height)
            {
                var chans = Cv2.Split(dst);
                chans[3].Dispose();
                chans[3] = _mask.Clone();
                dst.Dispose();
                dst = new Mat();
                Cv2.Merge(chans, dst);
                foreach (var c in chans) c.Dispose();
            }
            return dst;
        }

        /// <summary>
        /// 编辑器悬停:读数 + 悬浮放大镜。
        /// 放大镜计算(取色块 + 最近邻放大 + 转位图)挪到后台线程,UI 线程只做一次轻量推送;
        /// 后台未完成时直接丢弃本次请求,避免等待拖慢鼠标。
        /// 25×25 色块在 UI 线程持锁克隆(微秒级),后台只碰自己的克隆,
        /// 与载入/撤销/裁剪的 _editMat 替换+Dispose 彻底隔开,杜绝 use-after-dispose。
        /// </summary>
        public void OnImageMouseMove(int px, int py)
        {
            if (IsAtlasCanvas) return; //   图集画布无像素读数/放大镜
            Mat patch;
            string info;
            lock (_editMatLock)
            {
                if (_editMat == null) return;
                px = Math.Clamp(px, 0, _editMat.Cols - 1);
                py = Math.Clamp(py, 0, _editMat.Rows - 1);
                var v = _editMat.At<Vec3b>(py, px);
                info = $"({px},{py}) #{v.Item2:X2}{v.Item1:X2}{v.Item0:X2}";
                if ((DateTime.Now - _lastMag).TotalMilliseconds < 33) return; // 节流：此时 patch 尚未创建，无泄漏
                _lastMag = DateTime.Now;
                patch = new Mat();
                Cv2.GetRectSubPix(_editMat, new OpenCvSharp.Size(25, 25), new Point2f(px + 0.5f, py + 0.5f), patch);
            }
            lock (_magnifierLock)
            {
                if (_magnifierBusy) { patch.Dispose(); return; }
                _magnifierBusy = true;
            }
            Task.Run(() =>
            {
                ImageSource? bmp = null;
                try
                {
                    using (patch)
                    {
                        using var big = new Mat();
                        Cv2.Resize(patch, big, new OpenCvSharp.Size(170, 170), 0, 0, InterpolationFlags.Nearest);
                        bmp = ImageHelper.MatToBitmapSource(big);
                    }
                }
                catch { }
                finally
                {
                    lock (_magnifierLock) { _magnifierBusy = false; }
                }
                if (bmp != null) _magnifier.Update(bmp, info);
            });
        }
    }
}
