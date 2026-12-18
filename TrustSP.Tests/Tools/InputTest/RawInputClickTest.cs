using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TrustSP.Helpers;
using TrustSP.Tests.Core;
using TrustSP.Tests.DebugTools;

namespace TrustSP.Tests.Tools.InputTest;

/// <summary>
/// WM_INPUT（Raw Input）注入点击实验工具。
///
/// 原理：UE5 若走 Raw Input 路径读鼠标，PostMessage(WM_LBUTTONDOWN) 这类普通消息它根本不看，
///       只认 WM_INPUT。这里自己构造一个 RAWINPUT 结构，写进"游戏进程地址空间"，
///       再 PostMessage(hwnd, WM_INPUT, RIM_INPUT, 远程指针)。游戏 WndProc 收到后
///       GetRawInputData((HRAWINPUT)lParam, ...) 读到的就是我们伪造的鼠标事件。
///
/// ★ 为什么必须写进游戏进程：lParam 是游戏进程地址空间里的指针，传我们自己的内存地址
///   游戏去读会访问越界 → 直接 AccessViolationException 崩进程。
///
/// 仅用于测试验证，不改游戏任何数据：申请的临时内存在退出时 VirtualFreeEx 释放。
/// </summary>
public sealed class RawInputClickTest : IDebugToolTest
{
    public string Name => "WM_INPUT点击测试";
    public string Description => "Raw Input注入点击(默认1628,968) 每2秒一次 ESC退出";

    // ── 默认参数（1920x1080 逻辑帧坐标）──
    private const int DefaultX = 1628;
    private const int DefaultY = 968;
    private const int IntervalMs = 2000;

    // ── Win32 常量 ──
    private const uint WM_INPUT = 0x00FF;
    private const uint RIM_INPUT = 0x0000;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint MK_LBUTTON = 0x0001;

    private const uint RIM_TYPEMOUSE = 0x0000;
    private const ushort MOUSE_MOVE_ABSOLUTE = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;

    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint MEM_RELEASE = 0x8000;

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    // ── P/Invoke ──
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, int dwSize, uint flAllocationType, uint flProtect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesWritten);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, int dwSize, uint dwFreeType);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr hObject);

    // ── 结构（x64 布局，Marshal.SizeOf 应为 RAWINPUT=48）──
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWMOUSE
    {
        public ushort usFlags;
        public ushort _pad;              // 让联合体的 usButtonFlags 落在 offset 4
        public ushort usButtonFlags;
        public ushort usButtonData;
        public uint ulRawButtons;
        public int lLastX;
        public int lLastY;
        public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUT
    {
        public RAWINPUTHEADER header;
        public RAWMOUSE mouse;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private enum InjectMode { Absolute, ButtonsOnly, ComparePostMessage }

    public void Run(TestCaptureDrone drone)
    {
        Console.WriteLine("========================================");
        Console.WriteLine(" WM_INPUT（Raw Input）点击测试");
        Console.WriteLine("========================================");

        IntPtr hwnd = NativeMethods.FindWindow(GameConstants.GameWindowClass, null);
        if (hwnd == IntPtr.Zero)
        {
            Console.WriteLine("❌ 找不到游戏窗口（UnrealWindow），先启动游戏。");
            return;
        }

        if (!GetClientRect(hwnd, out var rc) || rc.Right <= 100 || rc.Bottom <= 100)
        {
            Console.WriteLine("❌ 读不到游戏客户区尺寸。");
            return;
        }
        GetWindowThreadProcessId(hwnd, out uint pid);
        Console.WriteLine($"窗口 0x{hwnd.ToInt64():X}  客户区 {rc.Right}x{rc.Bottom}  PID={pid}");

        Console.WriteLine();
        Console.WriteLine(" 注入方式：");
        Console.WriteLine("  [1] 绝对坐标 Raw Input（含 MOUSE_MOVE_ABSOLUTE + 左右键）★推荐先试");
        Console.WriteLine("  [2] 仅按键 Raw Input（先 SetCursorPos，再发无位移的按下/抬起）");
        Console.WriteLine("  [3] 对照：现有欺骗方式（WM_LBUTTONDOWN + 假前台）");
        Console.Write($" 选择 [1]: ");
        string? m = Console.ReadLine();
        var mode = m?.Trim() switch { "2" => InjectMode.ButtonsOnly, "3" => InjectMode.ComparePostMessage, _ => InjectMode.Absolute };

        Console.Write($" 点击坐标 X [默认 {DefaultX}]: ");
        string? xs = Console.ReadLine();
        int tx = int.TryParse(xs, out var txv) && xs != null && xs.Trim().Length > 0 ? txv : DefaultX;
        Console.Write($" 点击坐标 Y [默认 {DefaultY}]: ");
        string? ys = Console.ReadLine();
        int ty = int.TryParse(ys, out var tyv) && ys != null && ys.Trim().Length > 0 ? tyv : DefaultY;

        // 逻辑坐标(1920x1080) → 客户区 → 屏幕
        int cx = (int)Math.Round(tx * (double)rc.Right / 1920.0);
        int cy = (int)Math.Round(ty * (double)rc.Bottom / 1080.0);
        var pt = new POINT { X = cx, Y = cy };
        ClientToScreen(hwnd, ref pt);
        int screenW = GetSystemMetrics(SM_CXSCREEN), screenH = GetSystemMetrics(SM_CYSCREEN);
        int absX = (int)Math.Round(pt.X * 65535.0 / Math.Max(1, screenW - 1));
        int absY = (int)Math.Round(pt.Y * 65535.0 / Math.Max(1, screenH - 1));

        Console.WriteLine();
        Console.WriteLine($" 逻辑({tx},{ty}) → 客户区({cx},{cy}) → 屏幕({pt.X},{pt.Y}) → Raw绝对({absX},{absY})");
        Console.WriteLine($" 当前前台窗口 0x{GetForegroundWindow().ToInt64():X}（游戏={hwnd.ToInt64():X}）");
        Console.WriteLine($" 模式={mode}  间隔={IntervalMs}ms  按 ESC 退出");
        Console.WriteLine("----------------------------------------");

        int structSize = Marshal.SizeOf<RAWINPUT>();
        Console.WriteLine($" RAWINPUT 结构大小={structSize} 字节（x64 应为 48，若不是则结构对齐有误）");

        IntPtr hProc = IntPtr.Zero, remote = IntPtr.Zero, remoteUp = IntPtr.Zero;
        try
        {
            if (mode != InjectMode.ComparePostMessage)
            {
                hProc = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION, false, pid);
                if (hProc == IntPtr.Zero)
                {
                    Console.WriteLine($"❌ OpenProcess 失败，GetLastError={Marshal.GetLastWin32Error()}（游戏若是管理员权限，本工具也需管理员运行）");
                    return;
                }
                // 按下/抬起各用一块独立缓冲区：WM_INPUT 异步投递，避免覆盖正在被游戏读取的"按下"事件
                remote = VirtualAllocEx(hProc, IntPtr.Zero, structSize * 2, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remote == IntPtr.Zero)
                {
                    Console.WriteLine($"❌ VirtualAllocEx 失败，GetLastError={Marshal.GetLastWin32Error()}");
                    return;
                }
                remoteUp = new IntPtr(remote.ToInt64() + structSize);
                Console.WriteLine($"✅ 游戏进程内已分配 2 块 RAWINPUT 缓冲区 down=0x{remote.ToInt64():X} up=0x{remoteUp.ToInt64():X}");
            }

            int n = 0;
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Escape)
                {
                    Console.WriteLine("\n已按 ESC，退出。");
                    break;
                }

                n++;
                bool ok = mode switch
                {
                    InjectMode.Absolute => SendAbsolute(hProc, remote, remoteUp, structSize, hwnd, absX, absY),
                    InjectMode.ButtonsOnly => SendButtonsOnly(hProc, remote, remoteUp, structSize, hwnd, pt.X, pt.Y),
                    _ => SendCompare(hwnd, cx, cy)
                };
                Console.WriteLine($"[{n:00}] +{sw.Elapsed.TotalSeconds,7:F1}s  {(ok ? "已发送" : "发送失败")}  逻辑({tx},{ty})");

                // 分段 sleep，保持 ESC 响应
                int slept = 0;
                while (slept < IntervalMs)
                {
                    if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Escape)
                    {
                        Console.WriteLine("\n已按 ESC，退出。");
                        return;
                    }
                    int step = Math.Min(100, IntervalMs - slept);
                    System.Threading.Thread.Sleep(step);
                    slept += step;
                }
            }
        }
        finally
        {
            if (remote != IntPtr.Zero && hProc != IntPtr.Zero)
            {
                VirtualFreeEx(hProc, remote, 0, MEM_RELEASE);
                Console.WriteLine("已释放游戏进程内的临时缓冲区。");
            }
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }

    /// <summary>绝对坐标 Raw Input：移动 + 按下 + 抬起，三次 WM_INPUT。</summary>
    private bool SendAbsolute(IntPtr hProc, IntPtr remoteDown, IntPtr remoteUp, int size, IntPtr hwnd, int absX, int absY)
    {
        bool down = PostRaw(hProc, remoteDown, size, hwnd, MOUSE_MOVE_ABSOLUTE, RI_MOUSE_LEFT_BUTTON_DOWN, absX, absY);
        System.Threading.Thread.Sleep(30);
        bool up = PostRaw(hProc, remoteUp, size, hwnd, MOUSE_MOVE_ABSOLUTE, RI_MOUSE_LEFT_BUTTON_UP, absX, absY);
        return down && up;
    }

    /// <summary>仅按键 Raw Input：先把真光标放到目标，再发两次无位移的按下/抬起。</summary>
    private bool SendButtonsOnly(IntPtr hProc, IntPtr remoteDown, IntPtr remoteUp, int size, IntPtr hwnd, int screenX, int screenY)
    {
        SetCursorPos(screenX, screenY);
        System.Threading.Thread.Sleep(20);
        bool down = PostRaw(hProc, remoteDown, size, hwnd, 0, RI_MOUSE_LEFT_BUTTON_DOWN, 0, 0);
        System.Threading.Thread.Sleep(30);
        bool up = PostRaw(hProc, remoteUp, size, hwnd, 0, RI_MOUSE_LEFT_BUTTON_UP, 0, 0);
        return down && up;
    }

    private bool PostRaw(IntPtr hProc, IntPtr remote, int size, IntPtr hwnd, ushort flags, ushort buttonFlags, int lastX, int lastY)
    {
        var raw = new RAWINPUT
        {
            header = new RAWINPUTHEADER
            {
                dwType = RIM_TYPEMOUSE,
                dwSize = (uint)size,
                hDevice = new IntPtr(1),   // 伪设备句柄；GetRawInputData 读数据时不校验它
                wParam = new IntPtr(0)
            },
            mouse = new RAWMOUSE
            {
                usFlags = flags,
                usButtonFlags = buttonFlags,
                usButtonData = 0,
                ulRawButtons = 0,
                lLastX = lastX,
                lLastY = lastY,
                ulExtraInformation = 0
            }
        };

        byte[] bytes = StructToBytes(raw);
        if (!WriteProcessMemory(hProc, remote, bytes, bytes.Length, out int written) || written != bytes.Length)
        {
            Console.WriteLine($"  ⚠ WriteProcessMemory 失败 written={written} err={Marshal.GetLastWin32Error()}");
            return false;
        }

        bool posted = PostMessage(hwnd, WM_INPUT, new IntPtr(0), remote);  // wParam=RIM_INPUT
        if (!posted) Console.WriteLine($"  ⚠ PostMessage(WM_INPUT) 失败 err={Marshal.GetLastWin32Error()}");
        return posted;
    }

    /// <summary>对照：现有"欺骗方式"——假前台 + PostMessage 普通鼠标消息。</summary>
    private bool SendCompare(IntPtr hwnd, int clientX, int clientY)
    {
        Win32Input.FakeForeground(hwnd);
        IntPtr lp = (IntPtr)((clientY << 16) | (clientX & 0xFFFF));
        bool a = PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lp);
        bool b = PostMessage(hwnd, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), lp);
        System.Threading.Thread.Sleep(30);
        bool c = PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lp);
        return a && b && c;
    }

    private static byte[] StructToBytes<T>(T s) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        byte[] arr = new byte[size];
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(s, p, false);
            Marshal.Copy(p, arr, 0, size);
        }
        finally { Marshal.FreeHGlobal(p); }
        return arr;
    }
}
