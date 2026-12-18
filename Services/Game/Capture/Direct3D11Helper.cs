using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using WinRT;
using Device = SharpDX.Direct3D11.Device;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// D3D11 设备/纹理辅助。
    /// 原生设备静态共享（进程内只建一次；设备丢失时由 ResetDevice 丢弃后重建）。
    /// </summary>
    public static class Direct3D11Helper
    {
        internal static Guid ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        [ComImport]
        [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [ComVisible(true)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            nint GetInterface([In] ref Guid iid);
        }

        [DllImport(
            "d3d11.dll",
            EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice",
            SetLastError = true,
            CharSet = CharSet.Unicode,
            ExactSpelling = true,
            CallingConvention = CallingConvention.StdCall
        )]
        private static extern uint CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

        private static readonly object _deviceLock = new();
        private static Device? d3dDevice;

        public static IDirect3DDevice CreateDevice()
        {
            lock (_deviceLock)
            {
                d3dDevice ??= new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
                return CreateDirect3DDeviceFromSharpDXDevice(d3dDevice);
            }
        }

        /// <summary>设备丢失（DeviceRemoved / DeviceReset）后丢弃旧设备，下次 CreateDevice 重新创建。</summary>
        public static void ResetDevice()
        {
            lock (_deviceLock)
            {
                try { d3dDevice?.Dispose(); } catch { }
                d3dDevice = null;
            }
        }

        public static IDirect3DDevice CreateDirect3DDeviceFromSharpDXDevice(Device nativeDevice)
        {
            IDirect3DDevice device = default!;

            // 取 DXGI 接口，再用 WinRT 互操作包装成 IDirect3DDevice
            using (var dxgiDevice = nativeDevice.QueryInterface<SharpDX.DXGI.Device3>())
            {
                uint hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out nint pUnknown);
                if (hr == 0)
                {
                    device = MarshalInterface<IDirect3DDevice>.FromAbi(pUnknown);
                    Marshal.Release(pUnknown);
                }
                else
                {
                    throw new InvalidOperationException($"CreateDirect3D11DeviceFromDXGIDevice failed: 0x{hr:X8}");
                }
            }

            return device;
        }

        public static Texture2D CreateSharpDXTexture2D(IDirect3DSurface surface)
        {
            var access = surface.As<IDirect3DDxgiInterfaceAccess>();
            var d3dPointer = access.GetInterface(ID3D11Texture2D);
            var d3dSurface = new Texture2D(d3dPointer);
            return d3dSurface;
        }

        public static Texture2D CreateStagingTexture(Device device, int width, int height, ResourceRegion? region)
        {
            return new Texture2D(device, new Texture2DDescription
            {
                Width = region == null ? width : region.Value.Right - region.Value.Left,
                Height = region == null ? height : region.Value.Bottom - region.Value.Top,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                Usage = ResourceUsage.Staging,
                SampleDescription = new SampleDescription(1, 0),
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read,
                OptionFlags = ResourceOptionFlags.None
            });
        }
    }
}
