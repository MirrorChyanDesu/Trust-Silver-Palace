namespace TrustSP.Helpers
{
    public static class GameConstants
    {
        // 游戏本体进程名（虚幻引擎 Shipping 客户端）
        public const string GameExe = "SilverPalaceClient-Win64-Shipping.exe";

        // 启动器主进程名（注册表探测用列表见 LauncherExes）
        public const string LauncherProcess = "SilverPalaceLauncherCN";
        public static readonly string[] LauncherExes = { "SilverPalaceLauncherCN.exe", "SilverPalaceMonitorCN.exe" };

        // 游戏本体窗口：标题前缀（实际窗口标题为 "SilverPalace  "，末尾带空格）+ 类名
        public const string GameWindowTitle = "SilverPalace";
        public const string GameWindowClass = "UnrealWindow";

        // 启动器窗口：标题 + 类名 (Qt)
        public const string LauncherWindowTitle = "白银之城";
        public const string LauncherWindowClass = "Qt693QWindowOwnDCIcon";

    }
}