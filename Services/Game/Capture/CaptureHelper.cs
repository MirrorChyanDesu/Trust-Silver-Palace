using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace TrustSP.Services.Game.Capture
{
    /// <summary>
    /// WGC 互操作：从 HWND 创建 GraphicsCaptureItem。
    /// 直接 RoGetActivationFactory + 指定 IGraphicsCaptureItemInterop IID，
    /// 不依赖 CsWinRT 的 ObjectReference/MarshalString 包装，
    /// 对 CsWinRT 版本差异（net8 vs net10 SDK）更稳。
    /// </summary>
    internal static class CaptureHelper
    {
        // IGraphicsCaptureItemInterop：{3628E81B-3CAC-4C60-B7F4-23CE0E0C3356}
        private static readonly Guid InteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        // GraphicsCaptureItem：{79C3F95B-31F7-4EC2-A464-632EF5D30760}
        private static readonly Guid GraphicsCaptureItemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            nint CreateForWindow([In] nint window, [In] ref Guid iid);

            nint CreateForMonitor([In] nint monitor, [In] ref Guid iid);
        }

        // 让 WinRT 投影 API 可在无 DispatcherQueue 的后台线程使用（进程级 MTA，只增一次）
        private static nint _mtaCookie;

        [DllImport("api-ms-win-core-com-l1-1-0.dll")]
        private static extern int CoIncrementMTAUsage(out nint cookie);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string source, int length, out nint hstring);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(nint hstring);

        [DllImport("api-ms-win-core-winrt-l1-1-0.dll")]
        private static extern int RoGetActivationFactory(nint runtimeClassId, ref Guid iid, out nint factory);

        public static GraphicsCaptureItem CreateItemForWindow(nint hWnd)
        {
            if (_mtaCookie == 0)
            {
                Marshal.ThrowExceptionForHR(CoIncrementMTAUsage(out var cookie));
                _mtaCookie = cookie;
            }

            Marshal.ThrowExceptionForHR(WindowsCreateString(
                "Windows.Graphics.Capture.GraphicsCaptureItem",
                "Windows.Graphics.Capture.GraphicsCaptureItem".Length, out var hstr));
            try
            {
                var interopIid = InteropIid; // 静态只读字段不能直接传 ref，拷到局部变量
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstr, ref interopIid, out var interopPtr));
                var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(interopPtr);
                Marshal.Release(interopPtr); // GetObjectForIUnknown 又加了一次引用，工厂本身的引用在这里放掉
                try
                {
                    var iid = GraphicsCaptureItemGuid;
                    nint itemPtr = interop.CreateForWindow(hWnd, ref iid);
                    if (itemPtr == 0)
                        throw new InvalidOperationException("WGC: CreateForWindow 返回空指针");
                    return GraphicsCaptureItem.FromAbi(itemPtr);
                }
                finally
                {
                    Marshal.ReleaseComObject(interop);
                }
            }
            finally
            {
                WindowsDeleteString(hstr);
            }
        }
    }
}
