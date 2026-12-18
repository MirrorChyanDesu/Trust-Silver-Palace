using System;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.SpearFish;

public enum SpearFishActionKind { KeyPress, ClickCenter }

/// <summary>捕鱼按钮模块定义（模板名 / 搜索ROI / 动作 / 日志文案）。</summary>
public sealed record SpearFishButtonModule(
    string ChineseName,
    string TemplateName,
    Rect SearchRoi,
    SpearFishActionKind Kind,
    int VirtualKey,
    string LogText);

public static class VkEx
{
    public const int Q = 0x51, W = 0x57, E = 0x45, F = 0x46, Esc = 0x1B;
}

public static class SpearFishButtonModules
{
    public static readonly SpearFishButtonModule StartFishing = new("开始捕鱼", "Nte_StartFishing", new Rect(1559, 915, 127, 48), SpearFishActionKind.ClickCenter, 0, "开始捕鱼");
    public static readonly SpearFishButtonModule Harpoon = new("鱼叉", "Nte_Harpoon", new Rect(109, 891, 96, 84), SpearFishActionKind.KeyPress, VkEx.Q, "使用鱼叉捕鱼");
    public static readonly SpearFishButtonModule FishingNet = new("渔网", "Nte_FishingNet", new Rect(284, 888, 88, 93), SpearFishActionKind.KeyPress, VkEx.W, "使用渔网捕鱼");
    public static readonly SpearFishButtonModule Torpedo = new("鱼雷", "Nte_Torpedo", new Rect(463, 896, 81, 77), SpearFishActionKind.KeyPress, VkEx.E, "使用鱼雷捕鱼");
    public static readonly SpearFishButtonModule ClickBlank = new("点击空白继续", "Nte_ClickBlank", new Rect(846, 932, 131, 50), SpearFishActionKind.KeyPress, VkEx.Esc, "结束钓鱼返回");
    public static readonly SpearFishButtonModule Fishing = new("捕鱼", "Nte_Fishing", new Rect(1172, 571, 77, 38), SpearFishActionKind.KeyPress, VkEx.F, "F交互捕鱼");
    public static readonly SpearFishButtonModule FishPondEmpty = new("鱼池已空", "FishPondEmpty", new Rect(891, 502, 92, 70), SpearFishActionKind.KeyPress, 0, "鱼池已空");
}

/// <summary>前台物理辅助：光标移动 + 物理左/右键（仅前台驱动时使用；后台模式不用它）。</summary>
public static class FishMouseMover
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    private const uint LEFTDOWN = 0x02, LEFTUP = 0x04, RIGHTDOWN = 0x08, RIGHTUP = 0x10;

    /// <summary>把 1920×1080 设计坐标换算成屏幕坐标并移动真实光标。</summary>
    public static bool MoveToDesignPoint(IntPtr hwnd, int designX, int designY)
    {
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var rc)) return false;
        int clientW = rc.Right - rc.Left;
        if (clientW <= 0) return false;
        double scale = clientW / 1920.0;
        var p = new POINT { X = (int)Math.Round(designX * scale), Y = (int)Math.Round(designY * scale) };
        if (!ClientToScreen(hwnd, ref p)) return false;
        return SetCursorPos(p.X, p.Y);
    }

    public static void LeftClick()
    {
        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(60);
        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public static void RightClick()
    {
        mouse_event(RIGHTDOWN, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(60);
        mouse_event(RIGHTUP, 0, 0, 0, UIntPtr.Zero);
    }
}

/// <summary>
/// 执行模块动作。所有动作实时读取 IInputRouter.CurrentDrive（启动页「键鼠驱动」下拉）：
/// 按键 → router.KeyPress（跟随驱动）；左键 → router.ClickLogical（跟随驱动）；
/// 光标瞄准与物理右键仅前台驱动（物理点击/通用点击）执行，后台模式自动跳过。
/// </summary>
public sealed class SpearFishModuleExecutor(IInputRouter router, ILogService log)
{
    public void Execute(SpearFishButtonModule m, IntPtr hwnd, Rect hit1080, Rect? aim1080 = null)
    {
        // 每次动作实时读驱动的当前选择
        string driveRaw = router.CurrentDrive.ToString();
        bool isBackground = driveRaw.Contains("Background", StringComparison.OrdinalIgnoreCase);
        string drive = driveRaw switch
        {
            "Physical" => "物理点击",
            "Trick" => "通用点击",
            _ when isBackground => "后台点击",
            _ => driveRaw,
        };
        string fb = isBackground ? "后台" : "前台";

        // UI 按钮类（开始捕鱼）：走路由点击，跟随驱动
        if (m.Kind == SpearFishActionKind.ClickCenter)
        {
            router.ClickLogical(hwnd, hit1080.X + hit1080.Width / 2, hit1080.Y + hit1080.Height / 2, true);
            log.LogInfo($"[键鼠 {fb}→{drive}]{m.LogText}");
            return;
        }

        bool isWeapon = m.VirtualKey is VkEx.Q or VkEx.W or VkEx.E;

        // 瞄准：仅前台驱动移动真实光标；后台模式移动光标无意义且打扰操作，跳过
        if (isWeapon && !isBackground && aim1080 is not null)
        {
            int ax = aim1080.Value.X + aim1080.Value.Width / 2;
            int ay = aim1080.Value.Y + aim1080.Value.Height / 2;
            bool moved = FishMouseMover.MoveToDesignPoint(hwnd, ax, ay);
            log.LogDebug($"[捕鱼] 瞄准：光标→({ax},{ay}) {(moved ? "已移动" : "移动失败")}");
            Thread.Sleep(120);
        }

        // 按键（Q/W/E 切武器、F、Esc）：走路由，跟随驱动
        router.KeyPress(hwnd, m.VirtualKey, 50);
        log.LogInfo($"[键鼠 {fb}→{drive}]{m.LogText}");

        if (!isWeapon) return;

        Thread.Sleep(250); // 等游戏完成武器切换

        // 左键发射：走路由 ClickLogical —— 物理模式=物理左键，后台模式=后台左键，完全跟随下拉
        if (aim1080 is not null)
        {
            int ax = aim1080.Value.X + aim1080.Value.Width / 2;
            int ay = aim1080.Value.Y + aim1080.Value.Height / 2;
            router.ClickLogical(hwnd, ax, ay, true);
            log.LogInfo($"[键鼠 {fb}→{drive}]左键发射 @({ax},{ay})");
        }
        else
        {
            if (!isBackground) FishMouseMover.LeftClick();
            log.LogInfo($"[键鼠 {fb}→{drive}]左键发射");
        }

        // 右键：路由器无后台右键接口，不乱写。前台=物理右键；后台=跳过并记录
        if (!isBackground)
        {
            Thread.Sleep(150);
            FishMouseMover.RightClick();
            log.LogInfo("[键鼠 前台→物理]右键发射");
        }
        else
        {
            log.LogDebug("[捕鱼] 后台点击模式：右键为物理动作且路由器无后台右键接口，已跳过");
        }
    }
}
