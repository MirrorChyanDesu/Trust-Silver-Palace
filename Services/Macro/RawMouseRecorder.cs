using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TrustSP.Services.Macro
{
    /// <summary>
    /// 鼠标原始增量录制器：RIDEV_INPUTSINK 收 WM_INPUT，取 RAWMOUSE.lLastX/lLastY，
    /// 按 16ms 节拍累加后经 Delta 抛出。用于拖拽段录制——光标被钉在边缘时钩子坐标失效，
    /// raw 增量记录的是"手甩了多少"，不受光标位置影响。
    /// 必须在 UI 线程创建（HwndSource 需要消息泵）；Delta 在创建线程触发。
    /// </summary>
    public sealed class RawMouseRecorder : IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort USAGE_PAGE_GENERIC = 0x01;
        private const ushort USAGE_MOUSE = 0x02;
        private const ushort MOUSE_MOVE_ABSOLUTE = 0x0001;
        private const int EmitIntervalMs = 16; // 与 MacroSession.MoveRecordMinIntervalMs 对齐

        /// <summary>节拍化增量（设备计数，不缩放）。</summary>
        public event Action<int, int>? Delta;

        private HwndSource? _source;
        private bool _registered;
        private long _lastEmitMs;
        private int _accDx, _accDy;
        private readonly Stopwatch _sw = Stopwatch.StartNew();

        public RawMouseRecorder()
        {
            _source = new HwndSource(new HwndSourceParameters("TrustSP.RawMouseRecorder")
            {
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE：消息专用窗口，无可见 UI
            });
            _source.AddHook(WndProc);
            var rid = new RawInputDevice
            {
                UsagePage = USAGE_PAGE_GENERIC,
                Usage = USAGE_MOUSE,
                Flags = RIDEV_INPUTSINK,      // 后台也收（录制时焦点在游戏）
                HwndTarget = _source.Handle
            };
            _registered = RegisterRawInputDevices(new[] { rid }, 1,
                (uint)Marshal.SizeOf<RawInputDevice>());
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_INPUT) return IntPtr.Zero;
            // 不置 handled=true：WM_INPUT 需让 DefWindowProc 执行系统清理（MSDN 要求）
            uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
            uint size = 0;
            GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return IntPtr.Zero;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(lParam, RID_INPUT, buffer, ref size, headerSize) != size)
                    return IntPtr.Zero;
                var header = Marshal.PtrToStructure<RawInputHeader>(buffer);
                if (header.Type != 0) return IntPtr.Zero; // RIM_TYPEMOUSE = 0
                var mouse = Marshal.PtrToStructure<RawMouse>(
                    IntPtr.Add(buffer, (int)headerSize));
                if ((mouse.UsFlags & MOUSE_MOVE_ABSOLUTE) != 0) return IntPtr.Zero; // 触控/绘图板不计
                Accumulate(mouse.LLastX, mouse.LLastY);
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return IntPtr.Zero;
        }

        private void Accumulate(int dx, int dy)
        {
            if (dx == 0 && dy == 0) return;
            _accDx += dx; _accDy += dy;
            long now = _sw.ElapsedMilliseconds;
            if (now - _lastEmitMs < EmitIntervalMs) return;
            _lastEmitMs = now;
            int ex = _accDx, ey = _accDy;
            _accDx = 0; _accDy = 0;
            Delta?.Invoke(ex, ey);
        }

        public void Dispose()
        {
            if (_registered)
            {
                var rid = new RawInputDevice
                {
                    UsagePage = USAGE_PAGE_GENERIC, Usage = USAGE_MOUSE,
                    Flags = 0 /* RIDEV_REMOVE */, HwndTarget = IntPtr.Zero
                };
                RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf<RawInputDevice>());
                _registered = false;
            }
            if (_source != null) { _source.RemoveHook(WndProc); _source.Dispose(); _source = null; }
        }

        // ── Win32（RAWMOUSE 偏移对照 winuser.h：usFlags(0)+对齐(2)+union(4)+ulRawButtons(8)+lLastX(12)+lLastY(16)）──
        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr HwndTarget; }
        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputHeader { public uint Type; public uint Size; public IntPtr Hwnd; public IntPtr WParam; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct RawMouse
        {
            [FieldOffset(0)]  public ushort UsFlags;
            [FieldOffset(4)]  public ushort UsButtonFlags;
            [FieldOffset(6)]  public ushort UsButtonData;
            [FieldOffset(8)]  public uint UlRawButtons;
            [FieldOffset(12)] public int LLastX;
            [FieldOffset(16)] public int LLastY;
            [FieldOffset(20)] public uint UlExtraInformation;
        }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);
    }
}
