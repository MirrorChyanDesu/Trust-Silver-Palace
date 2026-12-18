using OpenCvSharp;
using System;
using System.Runtime.InteropServices;

namespace TrustSP.Services.Game
{
    public class ScreenCapturer
    {
        // ================= 基础 Win32 API =================
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        // 屏幕直读新增 API
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public uint biClrUsed; public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

        // 线程本地内存池，彻底消除高频 new byte[] 带来的 GC 卡顿
        [ThreadStatic] private static byte[]? _pixScratch;

        // ============ 引擎化模式（WGC / DWM）：常驻会话，失败回退 PrintWindow ============
        // 每个引擎跨帧复用（Start 成本高）；hwnd 变化重建；连续启动失败 3 次后本实例内固定回退。
        // 线程约束：引擎会话（WGC 帧池 / BitBlt DIB）不支持多线程同时 Capture，
        // GameService 在调用方层面用一把截图锁把所有 Capture 串行化，本类内部不再假设固定线程。
        private TrustSP.Services.Game.Capture.WgcCapture? _wgcEngine;
        private IntPtr _wgcHwnd;
        private int _wgcStartFails;
        private bool _wgcNoFrameLogged;
        private TrustSP.Services.Game.Capture.DwmSharedSurfaceCapture? _dwmEngine;
        private IntPtr _dwmHwnd;
        private int _dwmStartFails;
        private const int MaxEngineStartFails = 3;

        /// <summary>最近一帧的拍摄时刻（Environment.TickCount64 毫秒）；非 WGC 引擎为取到帧的时刻。</summary>
        public long LastFrameStampMs { get; private set; }

        /// <summary>引擎事件日志回调（WGC 回退 / 设备丢失等），可为空。</summary>
        public Action<string>? OnEngineLog { get; set; }

        // BitBlt 池化会话（DIBSection 常驻）：窗口/尺寸变化时重建
        private TrustSP.Services.Game.Capture.BitBltSession? _bitBltSession;
        private IntPtr _bitBltHwnd;

        // ================= 核心逻辑 =================

        /// <summary>默认截图引擎（配置为空或无法识别时使用）。</summary>
        public const string DefaultMode = "WGC";

        /// <summary>
        /// 设置页下拉框的引擎显示名，也是引擎编号的唯一来源：① WGC、② PrintWindow、③ DXGI、④ BitBlt、⑤ DWM。
        /// 引擎本身按名字识别（NormalizeMode），与编号无关；调整编号只需改这里和下方文档/日志文案。
        /// </summary>
        public static readonly string[] EngineDisplayNames =
            new[] { "① WGC", "② PrintWindow", "③ DXGI", "④ BitBlt", "⑤ DWM" };

        public static string NormalizeMode(string? raw) => raw switch
        {
            null or "" => DefaultMode,
            var s when s.Contains("WGC") => "WGC",
            var s when s.Contains("PrintWindow") => "PrintWindow",
            var s when s.Contains("DXGI") => "Screen",    // 把 DXGI 的坑位让给屏幕直读
            var s when s.Contains("BitBlt") => "BitBlt",
            var s when s.Contains("DWM") => "DWM",
            _ => DefaultMode
        };

        /// <summary>
        /// 引擎显示名（带当前编号，如 "① WGC"）。
        /// 按规范化后的引擎名查表得到，所以旧配置里的旧编号（如曾经的 "① PrintWindow"）会自动显示成现在的编号。
        /// </summary>
        public static string ModeDisplayName(string? raw)
        {
            string mode = NormalizeMode(raw);
            foreach (var name in EngineDisplayNames)
            {
                if (NormalizeMode(name) == mode) return name;
            }
            return EngineDisplayNames[0];
        }

        /// <summary>
        /// 引擎后台能力标签。
        /// 可后台 = 游戏窗口被其他窗口遮挡也能截到自己的画面；
        /// 需前台 = 读的是屏幕合成结果，窗口被遮挡就会截到遮挡它的窗口（不要求键盘焦点）。
        /// </summary>
        public static string ModeBackgroundTag(string? raw) => NormalizeMode(raw) switch
        {
            "Screen" => "【游戏窗口需前台】",   // ③ DXGI 档：屏幕直读
            _ => "【游戏窗口可后台】"
        };

        /// <summary>日志用完整描述，如 "① WGC【游戏窗口可后台】"。</summary>
        public static string DescribeEngine(string? raw) => ModeDisplayName(raw) + ModeBackgroundTag(raw);

        public Mat? Capture(IntPtr hWnd, string mode)
        {
            try
            {
                // 切走模式时停掉引擎会话，避免后台空转烧 GPU（WGC 帧池/DWM 表面都常驻）
                if (mode != "WGC") StopWgcEngine();
                if (mode != "DWM") StopDwmEngine();
                if (mode != "BitBlt") StopBitBltSession();

                LastFrameStampMs = Environment.TickCount64;
                Mat? mat = mode switch
                {
                    "BitBlt" => CaptureByBitBlt(hWnd),
                    "Screen" => CaptureByScreenRegion(hWnd),
                    "WGC" => CaptureByWgc(hWnd),
                    "DWM" => CaptureByDwm(hWnd),
                    _ => CaptureByPrintWindow(hWnd, 3)
                };

                // 兜底：如果抓到的是空图，或者由于全屏独占抓失败了，强制降级用 PrintWindow 再试一次
                if (mat == null || mat.Empty())
                {
                    LastFrameStampMs = Environment.TickCount64;
                    return CaptureByPrintWindow(hWnd, 3);
                }
                return mat;
            }
            catch { return null; }
        }

        // ============ WGC 引擎调度 ============
        private Mat? CaptureByWgc(IntPtr hWnd)
        {
            if (_wgcStartFails >= MaxEngineStartFails)
                return CaptureByPrintWindow(hWnd, 3); // 反复启动失败：本实例内固定回退，不再反复试
            try
            {
                if (_wgcEngine == null || _wgcHwnd != hWnd)
                {
                    _wgcEngine?.Dispose();
                    _wgcEngine = null;
                    _wgcHwnd = hWnd;
                    var engine = new TrustSP.Services.Game.Capture.WgcCapture { OnLog = OnEngineLog };
                    engine.Start(hWnd);
                    _wgcEngine = engine;
                    _wgcStartFails = 0;
                    _wgcNoFrameLogged = false;
                }
                if (_wgcEngine.DeviceLost)
                {
                    OnEngineLog?.Invoke("[截图] WGC 设备丢失，回退 PrintWindow 并丢弃旧设备");
                    _wgcStartFails = MaxEngineStartFails;
                    StopWgcEngine();
                    TrustSP.Services.Game.Capture.Direct3D11Helper.ResetDevice();
                    return CaptureByPrintWindow(hWnd, 3);
                }
                var mat = _wgcEngine.Capture(out long stampMs);
                if (mat != null && !mat.Empty())
                {
                    LastFrameStampMs = stampMs > 0 ? stampMs : Environment.TickCount64;
                    return mat;
                }
                // 新会话首帧还没到 / 本帧被丢弃 → PrintWindow 兜底，不影响常驻 WGC 会话
                if (!_wgcNoFrameLogged)
                {
                    _wgcNoFrameLogged = true;
                    var diag = _wgcEngine.SnapshotDiagnostics();
                    OnEngineLog?.Invoke($"[截图] WGC 暂未产出画面，先由 PrintWindow 兜底（回调 {diag.Callbacks} 次 / 异常 {diag.Errors} 次{(diag.LastError != null ? " / " + diag.LastError : "")}）");
                }
                LastFrameStampMs = Environment.TickCount64;
                return CaptureByPrintWindow(hWnd, 3);
            }
            catch (Exception ex)
            {
                _wgcStartFails++;
                OnEngineLog?.Invoke($"[截图] WGC 启动/抓帧失败（第 {_wgcStartFails} 次）: {ex.GetType().Name}: {ex.Message}");
                StopWgcEngine();
                TrustSP.Services.Game.Capture.Direct3D11Helper.ResetDevice();
                return CaptureByPrintWindow(hWnd, 3);
            }
        }

        /// <summary>取走 WGC 回读统计（平均回读耗时 / 样本数 / 被迫阻塞次数）；当前不是 WGC 返回 false。</summary>
        public bool ConsumeWgcReadbackStats(out double avgMs, out int samples, out int blocked)
        {
            var engine = _wgcEngine;
            if (engine != null)
            {
                var s = engine.ConsumeReadbackStats();
                avgMs = s.AvgMs;
                samples = s.Samples;
                blocked = s.BlockedCount;
                return true;
            }
            avgMs = 0;
            samples = 0;
            blocked = 0;
            return false;
        }

        // ============ DWM 共享表面引擎调度 ============
        private Mat? CaptureByDwm(IntPtr hWnd)
        {
            if (_dwmStartFails >= MaxEngineStartFails)
                return CaptureByPrintWindow(hWnd, 3);
            try
            {
                if (_dwmEngine == null || _dwmHwnd != hWnd)
                {
                    _dwmEngine?.Dispose();
                    _dwmEngine = null;
                    _dwmHwnd = hWnd;
                    var engine = new TrustSP.Services.Game.Capture.DwmSharedSurfaceCapture();
                    engine.Start(hWnd);
                    _dwmEngine = engine;
                    _dwmStartFails = 0;
                }
                var mat = _dwmEngine.Capture();
                if (mat != null && !mat.Empty()) return mat;
                return CaptureByPrintWindow(hWnd, 3);
            }
            catch
            {
                _dwmStartFails++;
                StopDwmEngine();
                return CaptureByPrintWindow(hWnd, 3);
            }
        }

        private void StopWgcEngine()
        {
            _wgcEngine?.Dispose();
            _wgcEngine = null;
            _wgcHwnd = IntPtr.Zero;
            _wgcStartFails = 0;
        }

        private void StopDwmEngine()
        {
            _dwmEngine?.Dispose();
            _dwmEngine = null;
            _dwmHwnd = IntPtr.Zero;
            _dwmStartFails = 0;
        }

        private void StopBitBltSession()
        {
            _bitBltSession?.Dispose();
            _bitBltSession = null;
            _bitBltHwnd = IntPtr.Zero;
        }

        private Mat? CaptureByScreenRegion(IntPtr hWnd)
        {
            if (!GetClientRect(hWnd, out RECT rc)) return null;
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            if (w <= 0 || h <= 0) return null;

            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hWnd, ref pt)) return null;

            IntPtr deskDC = GetDC(IntPtr.Zero);
            IntPtr memDC = CreateCompatibleDC(deskDC);
            IntPtr bmp = CreateCompatibleBitmap(deskDC, w, h);
            IntPtr old = SelectObject(memDC, bmp);

            Mat? result = null;
            GCHandle handle = default;

            try
            {
                //        核心   ：加入 CAPTUREBLT 标志 (0x40000000)
                // 防止无边框全屏被其他窗口遮挡导致截出黑屏
                if (BitBlt(memDC, 0, 0, w, h, deskDC, pt.X, pt.Y, 0x00CC0020 | 0x40000000))
                    result = ExtractMatFromBitmap(memDC, bmp, w, h, ref handle);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
                SelectObject(memDC, old);
                DeleteObject(bmp);
                DeleteDC(memDC);
                ReleaseDC(IntPtr.Zero, deskDC);
            }
            return result;
        }

        private Mat? CaptureByBitBlt(IntPtr hWnd)
        {
            if (!GetClientRect(hWnd, out RECT rect)) return null;
            int width = rect.Right - rect.Left; int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            try
            {
                // 池化会话：窗口变化、尺寸变化或会话失效时重建（DIBSection/DC 常驻，创建成本低）
                if (_bitBltSession == null || _bitBltHwnd != hWnd || _bitBltSession.Invalid ||
                    _bitBltSession.Width != width || _bitBltSession.Height != height)
                {
                    _bitBltSession?.Dispose();
                    _bitBltSession = null;
                    _bitBltSession = new TrustSP.Services.Game.Capture.BitBltSession(hWnd, width, height);
                    _bitBltHwnd = hWnd;
                }
                var mat = _bitBltSession.GetImage();
                if (mat == null)
                {
                    // BitBlt 失败：销毁会话强制下一帧重建
                    _bitBltSession.Dispose();
                    _bitBltSession = null;
                }
                return mat;
            }
            catch
            {
                StopBitBltSession();
                return null;
            }
        }

        private Mat? CaptureByPrintWindow(IntPtr hWnd, uint flags)
        {
            if (!GetClientRect(hWnd, out RECT rect)) return null;
            int width = rect.Right - rect.Left; int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            IntPtr hWndDC = GetWindowDC(hWnd);
            IntPtr mfcDC = CreateCompatibleDC(hWndDC);
            IntPtr saveBitMap = CreateCompatibleBitmap(hWndDC, width, height);
            IntPtr hOld = SelectObject(mfcDC, saveBitMap);

            Mat? result = null;
            GCHandle handle = default;

            try
            {
                if (PrintWindow(hWnd, mfcDC, flags))
                    result = ExtractMatFromBitmap(mfcDC, saveBitMap, width, height, ref handle);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
                SelectObject(mfcDC, hOld);
                DeleteObject(saveBitMap);
                DeleteDC(mfcDC);
                ReleaseDC(hWnd, hWndDC);
            }
            return result;
        }

        private Mat? ExtractMatFromBitmap(IntPtr mfcDC, IntPtr saveBitMap, int width, int height, ref GCHandle handle)
        {
            BITMAPINFO bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = width; bmi.bmiHeader.biHeight = -height;
            bmi.bmiHeader.biPlanes = 1; bmi.bmiHeader.biBitCount = 32; bmi.bmiHeader.biCompression = 0;

            int need = width * height * 4;
            byte[] pixels = (_pixScratch != null && _pixScratch.Length == need)
                ? _pixScratch : (_pixScratch = new byte[need]);

            int res = GetDIBits(mfcDC, saveBitMap, 0, (uint)height, pixels, ref bmi, 0);

            if (res > 0)
            {
                handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                IntPtr ptr = handle.AddrOfPinnedObject();

                using (var tempMat = Mat.FromPixelData(height, width, MatType.CV_8UC4, ptr, width * 4))
                {
                    var result = new Mat();
                    Cv2.CvtColor(tempMat, result, ColorConversionCodes.BGRA2BGR);
                    return result;
                }
            }
            return null;
        }
    }
}