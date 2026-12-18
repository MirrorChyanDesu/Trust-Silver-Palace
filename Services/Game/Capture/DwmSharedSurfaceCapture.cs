using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;
using SharpDX;
using SharpDX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// DWM 共享表面截图。
    /// 原理：user32 的 DwmGetDxSharedSurface（Win8 起导出的半公开 API）直接给出 DWM
    /// 合成好的窗口共享 DXGI 表面 → OpenSharedResource → staging 裁 client 区 → Mat。
    /// 特点：窗口被遮挡/覆盖也能截到完整内容，对 D3D 游戏最稳；最小化时返回 null。
    /// </summary>
    public sealed class DwmSharedSurfaceCapture : IDisposable
    {
        private nint _hWnd;

        private static readonly object LockObject = new();

        private Device? _d3dDevice;
        private ResourceRegion? _region; // null = 截整窗
        private Texture2D? _stagingTexture;

        private int _surfaceWidth;
        private int _surfaceHeight;

        public bool IsCapturing { get; private set; }

        // ---- Win32 ----
        [DllImport("user32.dll", EntryPoint = "DwmGetDxSharedSurface", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DwmGetDxSharedSurface(nint hWnd, out nint phSurface, out long pAdapterLuid, out long pFmtWindow, out long pPresentFlags, out long pWin32KUpdateId);

        [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(nint hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT pvAttribute, int cbAttribute);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int SW_RESTORE = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        public void Dispose()
        {
            Stop();
            GC.SuppressFinalize(this);
        }

        public void Start(nint hWnd)
        {
            Stop();
            _hWnd = hWnd;
            ShowWindow(hWnd, SW_RESTORE);
            _region = GetGameScreenInfo(hWnd);
            _d3dDevice = new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
            IsCapturing = true;
        }

        /// <summary>
        /// 从 GetWindowRect 的含阴影矩形截出 GetClientRect 矩形（游戏区域）。
        /// TOPMOST 窗口（全屏无边框常置顶）返回 null = 截整张表面。
        /// </summary>
        private static ResourceRegion? GetGameScreenInfo(nint hWnd)
        {
            var exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOPMOST) != 0)
                return null;

            GetWindowRect(hWnd, out var windowWithShadowRect);
            DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var windowRect, Marshal.SizeOf<RECT>());
            GetClientRect(hWnd, out var clientRect);

            var region = new ResourceRegion
            {
                Left = windowRect.Left - windowWithShadowRect.Left,
                // 标题栏 windowRect.Height - clientRect.Height，上阴影 windowRect.Top - windowWithShadowRect.Top
                Top = windowRect.Height - clientRect.Height + windowRect.Top - windowWithShadowRect.Top,
                Front = 0,
                Back = 1,
            };
            region.Right = region.Left + clientRect.Width;
            region.Bottom = region.Top + clientRect.Height;
            return region;
        }

        public Mat? Capture()
        {
            lock (LockObject)
            {
                if (_d3dDevice == null)
                {
                    Debug.WriteLine("[DWM Capture] D3D 设备为空。");
                    return null;
                }

                if (!DwmGetDxSharedSurface(_hWnd, out var phSurface, out _, out _, out _, out _))
                    return null;
                if (phSurface == 0)
                    return null;

                try
                {
                    using var surfaceTexture = _d3dDevice.OpenSharedResource<Texture2D>(phSurface);

                    // 表面尺寸变化（窗口 resize/首次）→ 重算裁剪区 + 重建 staging
                    if (_stagingTexture == null || _surfaceWidth != surfaceTexture.Description.Width ||
                        _surfaceHeight != surfaceTexture.Description.Height)
                    {
                        if (IsIconic(_hWnd))
                            return null;

                        _stagingTexture?.Dispose();
                        _stagingTexture = null;
                        _surfaceWidth = surfaceTexture.Description.Width;
                        _surfaceHeight = surfaceTexture.Description.Height;
                        _region = GetGameScreenInfo(_hWnd);
                    }

                    _stagingTexture ??= Direct3D11Helper.CreateStagingTexture(_d3dDevice, _surfaceWidth, _surfaceHeight, _region);
                    var mat = _stagingTexture.CreateMat(_d3dDevice, surfaceTexture, _region, out _);
                    return mat;
                }
                catch (SharpDXException)
                {
                    // 设备丢失：重建设备，本次返回 null（外层 ScreenCapturer 有 PrintWindow 兜底）
                    _d3dDevice?.Dispose();
                    _d3dDevice = new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
                }

                return null;
            }
        }

        public void Stop()
        {
            lock (LockObject)
            {
                _stagingTexture?.Dispose();
                _stagingTexture = null;
                _d3dDevice?.Dispose();
                _d3dDevice = null;
                _hWnd = 0;
                IsCapturing = false;
            }
        }
    }
}
