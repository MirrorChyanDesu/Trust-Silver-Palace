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

        // 游戏启动方式（AppConfig.LaunchMode 的取值）：
        //   Launcher = 唤醒官方启动器，由启动器完成基础包更新并点「进入游戏」（默认，原有流程）
        //   Direct   = 免启动器直启：复现启动器与游戏本体的共享内存握手，直接拉起 Shipping.exe；
        //              本体自带的资源热更仍会在加载界面进行，只有基础包大版本更新 / 直启失败才回退启动器
        public const string LaunchModeLauncher = "Launcher";
        public const string LaunchModeDirect = "Direct";

        // 启动器窗口：标题 + 类名 (Qt)
        public const string LauncherWindowTitle = "白银之城";
        public const string LauncherWindowClass = "Qt693QWindowOwnDCIcon";

    }
}