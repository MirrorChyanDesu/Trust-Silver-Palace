using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using TrustSP.Helpers;
using TrustSP.Services;
using TrustSP.Services.Toolkit;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 开发者工具箱 VM —— 帧管线部分。
    /// 职责：GrabOneFrame 抓帧管线、状态栏输出、放大镜、预览图取色点击。
    /// 字段全部声明在 DevToolsWindowViewModel.cs。
    /// </summary>
    public partial class DevToolsWindowViewModel : ObservableObject
    {
        // ============ 帧管线 ============

        /// <summary>
        /// 取一帧。toEditor=false:把画面刷到预览 UI(异步,不阻塞调用线程);toEditor=true:返回 BGR 帧(调用方负责 Dispose)。
        /// 注意:冻结(IsFrozen)时丢弃实时帧,保证框选快照与显示一致。
        /// </summary>
        private Mat? GrabOneFrame(bool toEditor = false, bool live = false)
        {
            // 自动保存连拍 / 编辑器打开期间暂停实时预览取帧,避免与截图抢同一路抓帧、截到刷新中的半帧。
            // 只用原因位,不改 IsLive / IsFrozen —— 用户开关的位置保持原样。
            if (live && IsPreviewSuspended) return null;
            try
            {
                var raw = _game.CaptureWindow();
                if (raw == null || raw.Empty())
                {
                    raw?.Dispose();
                    SetStatus("未获取画面(请先在【启动】页开启截图引擎)");
                    return null;
                }
                string srcInfo = $"{raw.Width}×{raw.Height}";
                // 标准尺寸直接复用 raw（GetLatest 已是独立副本，再 SyncNteRenderFrame 会白克隆 8MB/帧）
                Mat norm = (raw.Width == NteRenderContextManager.NteBaseWidth && raw.Height == NteRenderContextManager.NteBaseHeight)
                    ? raw
                    : _render.SyncNteRenderFrame(raw);
                if (!ReferenceEquals(norm, raw)) raw.Dispose();
                if (toEditor) return norm;
                // 冻结中:不替换 _frame,也不刷预览(冻结画面必须与 _regionBase 一致)
                if (live && IsFrozen) { norm.Dispose(); return null; }
                // 已有未落地的帧 → 丢弃本次(latest-wins),防止排队积压
                if (Interlocked.Exchange(ref _pendingFrameWrite, 1) == 1) { norm.Dispose(); return null; }
                int w, h;
                byte[] pixels;
                lock (_bgraLock)
                {
                    try
                    {
                        if (_bgraMat == null || _bgraMat.Width != norm.Width || _bgraMat.Height != norm.Height)
                        {
                            _bgraMat?.Dispose();
                            _bgraMat = new Mat();
                        }
                        Cv2.CvtColor(norm, _bgraMat, ColorConversionCodes.BGR2BGRA);
                        w = _bgraMat.Width;
                        h = _bgraMat.Height;
                        pixels = new byte[w * h * 4];
                        System.Runtime.InteropServices.Marshal.Copy(_bgraMat.Data, pixels, 0, pixels.Length);
                    }
                    finally
                    {
                        norm.Dispose(); // 内容已进快照,原帧可立刻释放
                    }
                }
                var app = Application.Current?.Dispatcher;
                if (app == null) { Interlocked.Exchange(ref _pendingFrameWrite, 0); return null; }
                app.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                {
                    try
                    {
                        // 竞态守卫:实时帧落地时若已进入冻结/框选,丢弃这帧,
                        // 保证按下鼠标之后屏幕画面与 _regionBase 永远是同一帧
                        if (live && IsFrozen) return;
                        // 1) 写入复用的 WriteableBitmap
                        WriteableBitmap wb;
                        lock (_wbGate)
                        {
                            if (_wbCache == null || _wbCache.PixelWidth != w || _wbCache.PixelHeight != h)
                                _wbCache = new WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                            wb = _wbCache;
                        }
                        wb.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
                        FrameImage = wb;
                        // 2) _frame(供取色/框选使用)由本帧快照重建 BGR,替换时释放旧帧
                        using (var bgraView = new Mat(h, w, MatType.CV_8UC4))
                        {
                            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bgraView.Data, pixels.Length);
                            if (_frame == null || _frame.Width != w || _frame.Height != h)
                            {
                                var old = _frame;
                                _frame = new Mat();
                                Cv2.CvtColor(bgraView, _frame, ColorConversionCodes.BGRA2BGR);
                                old?.Dispose();
                            }
                            else
                            {
                                Cv2.CvtColor(bgraView, _frame, ColorConversionCodes.BGRA2BGR);
                            }
                        }
                        // StatusText 降频到 4Hz:WrapPanel 每次文本变更都会重新 Measure,20Hz 无意义
                        long now = Environment.TickCount64;
                        if (now - Interlocked.Read(ref _lastStatusTicks) >= 250)
                        {
                            Interlocked.Exchange(ref _lastStatusTicks, now);
                            StatusText = $"1080P 帧 {w}×{h} · 来源 {srcInfo} · {DateTime.Now:HH:mm:ss}";
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _pendingFrameWrite, 0);
                    }
                }));
                return null;
            }
            catch (Exception ex)
            {
                SetStatus($"取帧失败: {ex.Message}");
                return null;
            }
        }

        private void SetStatus(string text) =>
            Application.Current?.Dispatcher?.BeginInvoke(() => StatusText = text);

        // ============ 鼠标交互(预览图) ============

        public void OnFrameMouseMove(int px, int py)
        {
            if (_frame == null) return;
            px = Math.Clamp(px, 0, _frame.Width - 1);
            py = Math.Clamp(py, 0, _frame.Height - 1);
            var bgr = _frame.At<Vec3b>(py, px);
            int b = bgr.Item0, g = bgr.Item1, r = bgr.Item2;
            var (h, s, v) = RgbToHsvDamo(r, g, b);
            string info = $"({px},{py}) #{r:X2}{g:X2}{b:X2}\nHSV {h}.{s}.{v} 灰度 {(299 * r + 587 * g + 114 * b) / 1000}";
            if ((DateTime.Now - _lastMagUpdate).TotalMilliseconds >= 33)
            {
                _lastMagUpdate = DateTime.Now;
                // 放大镜的 mag/big 两块 Mat 跨帧复用,不再每次鼠标移动都 new
                EnsureMagnifierMats();
                Cv2.GetRectSubPix(_frame, new OpenCvSharp.Size(MagSrcPx, MagSrcPx), new Point2f(px + 0.5f, py + 0.5f), _magMat!);
                Cv2.Resize(_magMat!, _magBigMat!, new OpenCvSharp.Size(MagDispPx, MagDispPx), 0, 0, InterpolationFlags.Nearest);
                _magnifier.Update(ImageHelper.MatToBitmapSource(_magBigMat!), info); // 放大镜服务内部已改 Background 优先级 + 单待处理帧
            }
        }

        /// <summary>放大镜工作 Mat(固定 25×25 → 170×170):首次或配置尺寸变化时重建。</summary>
        private void EnsureMagnifierMats()
        {
            if (_magMat != null && _magMat.Width == MagSrcPx && _magMat.Height == MagSrcPx) return;
            _magMat?.Dispose();
            _magMat = new Mat(MagSrcPx, MagSrcPx, MatType.CV_8UC3);
            _magBigMat?.Dispose();
            _magBigMat = new Mat(MagDispPx, MagDispPx, MatType.CV_8UC3);
        }

        public void PickAt(int px, int py)
        {
            if (_frame == null)
            {
                StatusText = "还没有画面:先抓取或开启实时预览";
                return;
            }
            px = Math.Clamp(px, 0, _frame.Width - 1);
            py = Math.Clamp(py, 0, _frame.Height - 1);
            var bgr = _frame.At<Vec3b>(py, px);
            int b = bgr.Item0, g = bgr.Item1, r = bgr.Item2;
            // 目标槽：DataGrid 手动选中的行优先(用于重取某一组)，否则取第一个未启用的组。
            var slot = SelectedPick ?? Picks.FirstOrDefault(p => !p.Enabled) ?? Picks[0];
            FillSlot(slot, $"{px},{py}", $"{r:X2}{g:X2}{b:X2}");
            // 写完必须立刻推进目标槽：SelectedPick 若停留在刚写过的行，
            // 下一次取色就会把它覆盖掉(此前"总在第一个、再取就覆盖"的根因)。
            // 同步给 DataGrid，选中高亮即"下一组"指示，用户能直接看见。
            var next = NextPickTarget(slot);
            SelectedPick = next;
            StatusText = $"已写入第 {slot.Index} 组 · ({px},{py}) · #{slot.RgbHex} → 下一组 第 {next.Index} 组";
            _log.LogDebug($"[工具箱] 取色 第{slot.Index}组 ({px},{py}) #{slot.RgbHex}，下一目标 第{next.Index}组(已启用 {Picks.Count(p => p.Enabled)}/{PickSlots})");
        }

        /// <summary>取色后的下一个目标：当前之后第一个空组 → 从头第一个空组 → 当前之后一行(全满时循环覆盖)。</summary>
        private PickPointItem NextPickTarget(PickPointItem current)
        {
            return Picks.FirstOrDefault(p => p.Index > current.Index && !p.Enabled)
                ?? Picks.FirstOrDefault(p => !p.Enabled)
                ?? Picks.FirstOrDefault(p => p.Index > current.Index)
                ?? Picks[0];
        }
    }
}
