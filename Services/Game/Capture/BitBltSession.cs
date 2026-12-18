using OpenCvSharp;
using System;
using System.Runtime.InteropServices;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// BitBlt 池化会话。
    /// DIBSection 常驻：BitBlt 直接写进共享内存，省掉每帧 GetDIBits + CreateCompatibleBitmap/DeleteObject；
    /// DC 常驻：省掉每帧 GetDC/CreateCompatibleDC/DeleteDC；
    /// 输出 24bpp BGR：省掉每帧整幅 BGRA2BGR 转换。
    /// 说明：OpenCvSharp 的 CvObject.ptr 是只读属性，无法通过子类化赋值接管缓冲释放，
    /// 故每帧拷入自持内存的 Mat（与其他引擎同语义，消费方正常 Dispose 即可）。
    /// 线程约束：单线程使用（ScreenCapturer 实例线程约束，与 WGC/DWM 引擎一致）。
    /// </summary>
    public class BitBltSession : IDisposable
    {
        // ================= Win32 API =================
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int index);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public uint biClrUsed; public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

        private const int RasterCaps = 38;   // GetDeviceCaps 索引
        private const int RcBitBlt = 1;      // RC_BITBLT
        private const int BitsPixel = 12;    // GetDeviceCaps 索引
        private const int Planes = 14;       // GetDeviceCaps 索引
        private const uint DibRgbColors = 0;
        private const int SrcCopy = 0x00CC0020;

        private readonly IntPtr _hWnd;
        private IntPtr _hdcSrc;
        private IntPtr _hdcDest;
        private IntPtr _hBitmap;
        private IntPtr _oldBitmap;
        private IntPtr _bitsPtr;           // DIBSection 共享内存指针（位图释放时由系统回收）
        private readonly int _stride;      // DIBSection 每行字节数（可能含 4 字节对齐填充）

        public int Width { get; }
        public int Height { get; }

        /// <summary>不是所有失效情况都能被检测到（窗口销毁/DC 失效等）。</summary>
        public bool Invalid =>
            _hWnd == IntPtr.Zero || _hdcSrc == IntPtr.Zero || _hdcDest == IntPtr.Zero ||
            _hBitmap == IntPtr.Zero || _bitsPtr == IntPtr.Zero;

        public BitBltSession(IntPtr hWnd, int w, int h)
        {
            if (hWnd == IntPtr.Zero) throw new ArgumentException("hWnd is invalid");
            if (w <= 0 || h <= 0) throw new ArgumentException("Invalid width or height");

            _hWnd = hWnd;
            Width = w;
            Height = h;

            try
            {
                _hdcSrc = GetDC(hWnd);
                if (_hdcSrc == IntPtr.Zero) throw new InvalidOperationException($"Failed to get DC for {hWnd}");

                // 设备能力检查
                if ((GetDeviceCaps(_hdcSrc, RasterCaps) & RcBitBlt) == 0)
                    throw new InvalidOperationException("BitBlt not supported");
                int bpp = GetDeviceCaps(_hdcSrc, BitsPixel);
                if (bpp != 32 && bpp != 24)
                    throw new InvalidOperationException("BitBlt only support 24 or 32 bit pixel color");
                if (GetDeviceCaps(_hdcSrc, Planes) > 1)
                    throw new InvalidOperationException("BitBlt only support 1 plane");

                _hdcDest = CreateCompatibleDC(_hdcSrc);
                if (_hdcDest == IntPtr.Zero) throw new InvalidOperationException("Failed to create CompatibleDC");

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = Width,
                        biHeight = -Height,  // Top-down
                        biPlanes = 1,
                        biBitCount = 24,     // 内存里是 BGR，与下游 Mat 语义一致
                        biCompression = 0,   // BI_RGB
                        biSizeImage = 0
                    }
                };
                _hBitmap = CreateDIBSection(_hdcDest, ref bmi, DibRgbColors, out _bitsPtr, IntPtr.Zero, 0);
                if (_hBitmap == IntPtr.Zero || _bitsPtr == IntPtr.Zero)
                    throw new InvalidOperationException("Failed to create DIBSection");

                // 24bpp BI_RGB 的行步长：每行按 4 字节对齐
                _stride = (Width * 3 + 3) & ~3;

                _oldBitmap = SelectObject(_hdcDest, _hBitmap);
                if (_oldBitmap == IntPtr.Zero) throw new InvalidOperationException("Failed to select object");
            }
            catch
            {
                ReleaseResources();
                throw;
            }
            finally
            {
                GdiFlush();
            }
        }

        /// <summary>调用 GDI 复制到 DIBSection，再拷入自持内存的 BGR Mat 返回。</summary>
        public unsafe Mat? GetImage()
        {
            if (Invalid) return null;

            bool success = BitBlt(_hdcDest, 0, 0, Width, Height, _hdcSrc, 0, 0, SrcCopy);
            if (!success || !GdiFlush()) return null;

            var mat = new Mat(Height, Width, MatType.CV_8UC3);
            int step = Width * 3;
            byte* dst = (byte*)mat.DataPointer;
            if (_stride == step)
            {
                Buffer.MemoryCopy(_bitsPtr.ToPointer(), dst, (long)step * Height, (long)step * Height);
            }
            else
            {
                // 行对齐填充：逐行拷贝成打包布局
                for (int i = 0; i < Height; i++)
                {
                    Buffer.MemoryCopy((void*)(_bitsPtr + _stride * i), dst + step * i, step, step);
                }
            }
            return mat;
        }

        public void Dispose()
        {
            ReleaseResources();
            GC.SuppressFinalize(this);
        }

        private void ReleaseResources()
        {
            GdiFlush();

            if (_oldBitmap != IntPtr.Zero)
            {
                // 先选回旧位图再释放 _hBitmap
                SelectObject(_hdcDest, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }

            if (_hBitmap != IntPtr.Zero)
            {
                DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
            }

            if (_hdcDest != IntPtr.Zero)
            {
                DeleteDC(_hdcDest);
                _hdcDest = IntPtr.Zero;
            }

            if (_hdcSrc != IntPtr.Zero)
            {
                ReleaseDC(_hWnd, _hdcSrc);
                _hdcSrc = IntPtr.Zero;
            }

            _bitsPtr = IntPtr.Zero;
        }
    }
}
