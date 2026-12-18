using System;
using System.Runtime.InteropServices;

namespace TrustSP.Helpers
{
    public static class Win32Input
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion U; }
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx; public int dy; public uint mouseData;
            public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk; public ushort wScan; public uint dwFlags;
            public uint time; public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);

        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint uPeriod);

        // 用于发送焦点欺骗消息
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_ACTIVATE = 0x0006;
        private const uint WM_ACTIVATEAPP = 0x001C;
        private const uint WM_SETFOCUS = 0x0007;
        private const uint WM_MOUSEACTIVATE = 0x0021;

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_SCANCODE = 0x0008;
        public const uint MAPVK_VK_TO_VSC = 0;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;

        /// <summary>
        /// 强行告诉窗口它获得了焦点，防止底层丢弃输入。
        /// </summary>
        public static void FakeForeground(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            PostMessage(hWnd, WM_ACTIVATEAPP, (IntPtr)1, IntPtr.Zero);
            PostMessage(hWnd, WM_ACTIVATE, (IntPtr)1, IntPtr.Zero);
            PostMessage(hWnd, WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero);
            PostMessage(hWnd, WM_MOUSEACTIVATE, (IntPtr)1, IntPtr.Zero);
        }

        public static void KeyDown(int vk) => SendKey(vk, false);
        public static void KeyUp(int vk) => SendKey(vk, true);

        private static void SendKey(int vk, bool up)
        {
            ushort scanCode = (ushort)MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC);
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = 0;
            inputs[0].U.ki.wScan = scanCode;
            inputs[0].U.ki.dwFlags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0);

            uint result = SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (result != 1) { /* 记录日志：输入被 UIPI 阻挡 */ }
        }

        public static void MouseMoveAbsolute(int x, int y)
        {
            int screenW = GetSystemMetrics(78); // SM_CXVIRTUALSCREEN
            int screenH = GetSystemMetrics(79); // SM_CYVIRTUALSCREEN
            int screenX = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
            int screenY = GetSystemMetrics(77); // SM_YVIRTUALSCREEN

            int absX = (int)(((x - screenX) * 65535.0) / screenW);
            int absY = (int)(((y - screenY) * 65535.0) / screenH);

            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
            inputs[0].U.mi.dx = absX;
            inputs[0].U.mi.dy = absY;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void MouseMoveRelative(int dx, int dy)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_MOVE;
            inputs[0].U.mi.dx = dx;
            inputs[0].U.mi.dy = dy;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void MouseClick(string button, bool down)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = button switch
            {
                "Left" => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
                "Right" => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
                "Middle" => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
                _ => 0
            };
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public static void MouseWheel(int delta)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = MOUSEEVENTF_WHEEL;
            inputs[0].U.mi.mouseData = (uint)delta;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        /// <summary>
        /// 按住左键拖动：先 LeftDown，再分步相对移动，最后 LeftUp。
        /// 用于"只认拖拽、不吃滚轮"的游戏列表（异象追猎的海囚/囿巢鸟/斑蝶）。
        /// 调用前光标应已在列表区（由 PrepareCursorForScroll 放置）。
        /// </summary>
        /// <param name="dy">垂直位移，负值=往上拖（把下方列表项拖进视野）。</param>
        /// <param name="steps">分几步移动，步数越多越像真人拖拽、越容易被列表识别。</param>
        /// <param name="stepDelayMs">每步之间的间隔。</param>
        public static void MouseDrag(int dy, int steps = 8, int stepDelayMs = 20)
        {
            MouseClick("Left", true);
            try
            {
                int per = dy / steps;
                int remainder = dy - per * steps;
                for (int i = 0; i < steps; i++)
                {
                    int stepDy = per + (i == steps - 1 ? remainder : 0);
                    if (stepDy != 0) MouseMoveRelative(0, stepDy);
                    System.Threading.Thread.Sleep(stepDelayMs);
                }
            }
            finally
            {
                MouseClick("Left", false);
            }
        }

        /// <summary>
        /// 带"玩家抢鼠标"守卫的拖拽：每拖一步后校验
        /// ① 游戏窗口是否仍在前台（玩家 Alt+Tab / 点别的窗口）
        /// ② 光标相邻两步是否突跳（玩家在游戏窗口内甩鼠标）。
        /// 命中任一即松开左键、作废本次拖拽并返回 false，由调用方等待玩家松手后重试。
        /// 用"相邻步突跳"而非"累计理论位移"判断，是为了不受系统鼠标加速影响（每步实际位移可能不同，
        /// 但相邻步幅度相近，突然放大才算被抢）。
        /// </summary>
        /// <param name="dy">垂直位移，负值=往上拖。</param>
        /// <param name="hwnd">游戏窗口句柄，用于前台检测；IntPtr.Zero 跳过前台检测。</param>
        /// <param name="jumpThresholdPx">相邻两步光标位移之和超过此值，判定为玩家甩鼠标。</param>
        /// <param name="abortReason">作废原因（供日志）。</param>
        /// <returns>true=完整拖完；false=中途被抢、已松开左键作废。</returns>
        public static bool MouseDragGuarded(int dy, IntPtr hwnd, int jumpThresholdPx,
            out string? abortReason, int steps = 8, int stepDelayMs = 20)
        {
            abortReason = null;
            if (steps < 1) steps = 1;
            if (!GetCursorPos(out var prev))
            {
                abortReason = "读不到光标起点";
                return false;
            }

            MouseClick("Left", true);
            int notFollowed = 0;
            try
            {
                int per = dy / steps;
                int remainder = dy - per * steps;
                for (int i = 0; i < steps; i++)
                {
                    int stepDy = per + (i == steps - 1 ? remainder : 0);
                    if (stepDy != 0) MouseMoveRelative(0, stepDy);
                    System.Threading.Thread.Sleep(stepDelayMs);

                    // ① 前台检测：玩家切到别的窗口抢走鼠标
                    if (hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() != hwnd)
                    {
                        abortReason = "游戏窗口失去前台";
                        return false;
                    }

                    // ② 单步突跳检测：玩家在游戏窗口内甩鼠标
                    if (!GetCursorPos(out var now))
                    {
                        abortReason = "读不到光标位置";
                        return false;
                    }
                    int jumped = Math.Abs(now.X - prev.X) + Math.Abs(now.Y - prev.Y);
                    if (jumped > jumpThresholdPx)
                    {
                        abortReason = $"光标单步突跳 {jumped}px";
                        return false;
                    }

                    // ③ 方向对照：玩家抢走后往反方向拽，是比"突跳"更硬的证据
                    int actualDy = now.Y - prev.Y;
                    if (stepDy != 0)
                    {
                        if (actualDy != 0 && Math.Sign(actualDy) != Math.Sign(stepDy) && Math.Abs(actualDy) >= 8)
                        {
                            abortReason = $"光标反向移动 {actualDy}px（指令 {stepDy}px）";
                            return false;
                        }

                        // ④ 完全不跟随：游戏锁了光标，或玩家按住不动（注入的位移被吃掉了）
                        if (Math.Abs(stepDy) >= 8 && Math.Abs(actualDy) <= 2)
                        {
                            if (++notFollowed >= 2)
                            {
                                abortReason = $"光标连续 {notFollowed} 步没跟随指令（{stepDy}px→{actualDy}px）";
                                return false;
                            }
                        }
                        else
                        {
                            notFollowed = 0;
                        }
                    }

                    prev = now;
                }
                return true;   // 完整拖完（调用方负责把光标拉回锚点）
            }
            finally
            {
                MouseClick("Left", false);   // 成功或作废都松开左键，绝不留在按下状态
            }
        }
    }
}