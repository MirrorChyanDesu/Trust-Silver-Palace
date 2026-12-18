using TrustSP.Helpers;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Game;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace TrustSP.Services.Implementations
{
    /// <summary>
    /// 游戏窗口截图服务。
    ///
    /// 【设计：按需主动截图，不常驻抓帧线程】
    /// 这里不再维护一个后台线程不停地截图再缓存"最新帧"，而是谁需要画面谁调用一次截图：
    ///   · 引擎主循环每一轮开头调一次 CaptureFrame()，截到的新帧立刻归一化、发布、推预览、做巡检；
    ///   · 业务/工具（开发者工具抓图、音游判定、宏录制场景探测、空闲守护）需要画面时也主动截一张。
    /// 每次调用拿到的都是"此刻"的画面，帧龄只等于这一张图本身的截图耗时（PrintWindow 约几十毫秒），
    /// 不会在两级缓存里多等一个抓帧周期 + 一个主循环周期。
    ///
    /// 【为什么不沿用"后台线程 + 单槽缓存"】
    /// 旧结构里抓帧线程约 16 FPS 生产、主循环约 10 FPS 消费，两边节奏不同步：
    ///   1. 消费者永远拿到"上一轮抓到的"帧，帧龄天然多出 0.1~0.3 秒（最坏 0.6 秒）；
    ///   2. 抓帧线程生产的帧有相当一部分没等到消费就被新帧覆盖，白白消耗截图耗时；
    ///   3. 两条线程各自 Sleep，帧率上限被"抓帧间隔 + 主循环空等"叠加压低。
    /// 改成主动截图后，一轮 = 截图 + 处理 + 剩余时间等待，节拍由实际耗时决定，截图不再浪费，
    /// 帧率上限直接等于"截图耗时允许的速度"，并且每一帧都是刚截到的。
    ///
    /// 【线程安全】
    /// ScreenCapturer 内部引擎会话（WGC 帧池 / BitBlt DIB）按单实例复用，不支持多线程同时 Capture；
    /// 而主循环、业务、工具可能在不同线程同时来截图，所以所有截图调用统一经过 _captureLock 串行化，
    /// 后到者排队等前一张截完再截，不会出现两个线程同时读同一个引擎会话的半帧。
    /// </summary>
    public class GameService : IGameService
    {
        public bool IsBackgroundMode { get; set; } = false;
        public string CurrentModeName { get; private set; } = ScreenCapturer.DefaultMode;
        /// <summary>带序号的引擎显示名（如 "① WGC"），日志用。</summary>
        public string CurrentModeDisplay { get; private set; } = ScreenCapturer.EngineDisplayNames[0];
        private IntPtr _currentHwnd = IntPtr.Zero;

        private readonly WindowFinder _windowFinder = new();
        private readonly ScreenCapturer _screenCapturer = new();
        private readonly WindowMessenger _windowMessenger;
        private readonly IInputService _inputService;
        private readonly ILogService _logService;

        /// <summary>串行化所有截图调用：ScreenCapturer 的引擎会话不支持并发 Capture，必须一张截完再截下一张。</summary>
        private readonly object _captureLock = new();

        /// <summary>主循环节拍（毫秒）。由 UpdateCaptureInterval 同步自 TriggerInterval 配置，主循环每轮读取。</summary>
        private int _uiIntervalMs = 50;

        // ── 截图健康度统计（供心跳日志；全部在 _captureLock 内累加，Consume* 取走并清零）──
        /// <summary>累计成功截图次数：心跳用区间增量 ÷ 区间秒数 = 截图帧率。</summary>
        private long _framesCaptured;
        /// <summary>最近一次成功截图的拍摄时刻（TickCount64 毫秒）。用它算"画面已多久没更新"。</summary>
        private long _lastStampMs;
        /// <summary>单帧截图耗时累计与样本数：心跳取平均后清零。</summary>
        private long _costSumMs;
        private int _costCount;

        public GameService(IInputService inputService, ILogService logService)
        {
            _inputService = inputService;
            _logService = logService;
            _windowMessenger = new WindowMessenger();
            _screenCapturer.OnEngineLog = msg => _logService.LogCapture(msg);
        }

        public async Task<bool> AutoLaunchGameAsync(string? configuredLauncherPath, CancellationToken token)
        {
            var gameProc = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameConstants.GameExe)).FirstOrDefault();
            if (gameProc != null) return true;

            string? launchPath = configuredLauncherPath;
            if (string.IsNullOrWhiteSpace(launchPath) || !File.Exists(launchPath))
                launchPath = RegistryHelper.FindLauncherPath();

            if (!string.IsNullOrWhiteSpace(launchPath) && File.Exists(launchPath))
            {
                Process.Start(new ProcessStartInfo { FileName = launchPath, UseShellExecute = true });
            }

            for (int i = 0; i < 600; i++)
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(1000, token);
                var newGameProc = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameConstants.GameExe)).FirstOrDefault();
                if (newGameProc != null) return true;
            }
            return false;
        }

        public IntPtr FindWindowForProcess(int pid, string? className = null, string? titlePrefix = null)
        {
            return _windowFinder.FindWindowForProcess(pid, className, titlePrefix);
        }

        public async Task<IntPtr> WaitForGameWindowAsync(CancellationToken token)
        {
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 120; i++)
            {
                if (token.IsCancellationRequested) return IntPtr.Zero;

                var gameProc = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameConstants.GameExe)).FirstOrDefault();
                if (gameProc != null)
                {
                    hwnd = FindWindowForProcess(gameProc.Id, GameConstants.GameWindowClass, GameConstants.GameWindowTitle);
                    if (hwnd != IntPtr.Zero) return hwnd;
                }
                await Task.Delay(1000, token);
            }
            return IntPtr.Zero;
        }

        public string? GetRunningGamePath()
        {
            try
            {
                var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameConstants.GameExe));
                if (processes.Length > 0)
                {
                    var mainModule = processes[0].MainModule;
                    if (mainModule != null) return mainModule.FileName;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 绑定截图目标：记录窗口句柄与截图引擎，并给窗口发激活/保活消息。
        /// 这里只做"绑定"，不启动任何抓帧线程——之后每次 CaptureFrame() 都是对该窗口、按该引擎截一张新图。
        /// minIntervalMs 只记录主循环节拍（真正的等待在主循环里按本轮剩余时间做），保留参数是为了调用方签名不变。
        /// </summary>
        public void StartCapture(IntPtr hWnd, string? captureMode, int minIntervalMs)
        {
            lock (_captureLock)
            {
                _currentHwnd = hWnd;
                CurrentModeName = ScreenCapturer.NormalizeMode(captureMode);
                CurrentModeDisplay = ScreenCapturer.ModeDisplayName(captureMode);
                _uiIntervalMs = Math.Max(1, minIntervalMs);
                // 新一轮绑定：统计从零开始，心跳不会把上一轮的帧数/耗时算进来
                _framesCaptured = 0;
                _costSumMs = 0;
                _costCount = 0;
                _lastStampMs = 0;
            }
            _logService.LogInfo($"[截图引擎] 本次启用 {ScreenCapturer.DescribeEngine(captureMode)}");

            _windowMessenger.SendActivateMessages(hWnd);
            _windowMessenger.StartKeepAlive(hWnd);
        }

        /// <summary>
        /// 运行中切换截图引擎：只改模式名，下一次 CaptureFrame() 即按新引擎截图。
        /// ScreenCapturer 内部会自动停掉旧引擎会话、按新模式建新会话。
        /// </summary>
        public void UpdateCaptureMode(string? captureMode)
        {
            lock (_captureLock)
            {
                CurrentModeName = ScreenCapturer.NormalizeMode(captureMode);
                CurrentModeDisplay = ScreenCapturer.ModeDisplayName(captureMode);
            }
        }

        /// <summary>主循环每轮同步节拍配置（TriggerInterval 毫秒）。</summary>
        public void UpdateCaptureInterval(int minIntervalMs)
        {
            lock (_captureLock) _uiIntervalMs = Math.Max(1, minIntervalMs);
        }

        /// <summary>当前节拍（毫秒），主循环据此决定本轮还剩多少时间可以等。</summary>
        public int CaptureIntervalMs { get { lock (_captureLock) return _uiIntervalMs; } }

        /// <summary>
        /// 主动截一张新帧（未归一化的原始客户区帧，调用方负责 Dispose）。
        /// ShotAtMs = 该帧的拍摄时刻（Environment.TickCount64 毫秒）：WGC 用帧池给出的帧时间戳（帧可能是队列里的旧画面），
        /// 其他引擎用截图动作时刻。预览延迟、帧龄都从这个时刻算起。
        /// 截图失败（窗口最小化/句柄失效/引擎异常）返回 Frame=null，调用方自行决定重试或放弃。
        /// </summary>
        public (Mat? Frame, long ShotAtMs) CaptureFrame()
        {
            lock (_captureLock)
            {
                IntPtr hwnd = _currentHwnd;
                if (hwnd == IntPtr.Zero || NativeMethods.IsIconic(hwnd)) return (null, 0);

                var sw = Stopwatch.StartNew();
                Mat? frame = null;
                try { frame = _screenCapturer.Capture(hwnd, CurrentModeName); }
                catch { frame = null; }
                long costMs = sw.ElapsedMilliseconds;

                if (frame == null || frame.Empty())
                {
                    frame?.Dispose();
                    return (null, 0);
                }

                long stampMs = _screenCapturer.LastFrameStampMs;
                if (stampMs <= 0) stampMs = Environment.TickCount64;

                _framesCaptured++;
                _costSumMs += costMs;
                _costCount++;
                _lastStampMs = stampMs;
                return (frame, stampMs);
            }
        }

        /// <summary>对指定窗口主动截一张（不改变当前绑定；给"还没绑定/绑定别的窗口"的调用方用，如空闲守护、重启流程）。</summary>
        public Mat? CaptureWindowOf(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || NativeMethods.IsIconic(hWnd)) return null;
            lock (_captureLock)
            {
                try { return _screenCapturer.Capture(hWnd, CurrentModeName); }
                catch { return null; }
            }
        }

        /// <summary>
        /// 主动截一张当前绑定窗口的画面。调用方负责 Dispose。
        /// 旧实现返回后台抓帧线程缓存的"最新帧"，现在每次调用都是真·新截图，调用方拿到即可用。
        /// </summary>
        public Mat? CaptureWindow() => CaptureFrame().Frame;

        /// <summary>
        /// 主动截一张并带上拍摄时刻（DateTime 版，音游/宏录制等需要"这帧有多旧"的调用方用）。
        /// 返回的帧是独立副本，调用方负责 Dispose。
        /// </summary>
        public (Mat? Frame, DateTime ShotAt) GetLatestFrameWithTimestamp()
        {
            var (frame, stampMs) = CaptureFrame();
            return (frame, stampMs > 0 ? DateTime.Now - TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - stampMs)) : DateTime.MinValue);
        }

        /// <summary>
        /// 主动截一张并带上拍摄时刻（TickCount64 毫秒版）。主循环用它统计「截图 → 预览显示」延迟。
        /// 方法名沿用旧接口以减少改动；语义已是"现截一张"，不再是"取缓存"。
        /// </summary>
        public (Mat? Frame, long ShotAtMs) GetLatestFrameWithTickMs() => CaptureFrame();

        /// <summary>累计成功截图次数（心跳用区间增量算截图帧率）。</summary>
        public long GetCapturedFrameCount() { lock (_captureLock) return _framesCaptured; }

        /// <summary>取走自上次调用以来的平均单帧截图耗时（毫秒）并清零。</summary>
        public double ConsumeAvgCaptureCostMs()
        {
            lock (_captureLock)
            {
                if (_costCount == 0) return 0;
                double avg = (double)_costSumMs / _costCount;
                _costSumMs = 0;
                _costCount = 0;
                return avg;
            }
        }

        /// <summary>
        /// 距离最近一次成功截图过去了多少毫秒。
        /// 主动截图模式下，引擎运行时这个值 ≈ 一轮节拍；若持续增长说明截图一直失败（窗口最小化/句柄失效）。
        /// </summary>
        public long GetCaptureFrameAgeMs()
        {
            lock (_captureLock)
            {
                if (_lastStampMs <= 0) return long.MaxValue;
                return Math.Max(0, Environment.TickCount64 - _lastStampMs);
            }
        }

        /// <summary>截图引擎内部诊断文本（WGC 回读耗时/阻塞次数），非 WGC 引擎返回空串。</summary>
        public string GetCaptureEngineDiagnostics()
        {
            lock (_captureLock)
            {
                if (!_screenCapturer.ConsumeWgcReadbackStats(out double avg, out int samples, out int blocked)) return string.Empty;
                return $" | WGC 回读 均 {avg:F0} ms（{samples} 帧" + (blocked > 0 ? $"，阻塞 {blocked} 次" : "") + "）";
            }
        }

        /// <summary>解绑：清掉窗口句柄，之后 CaptureFrame() 返回空；保活消息停止。</summary>
        public void StopCapture()
        {
            lock (_captureLock) _currentHwnd = IntPtr.Zero;
            _windowMessenger.StopKeepAlive();
        }

        public void Click(IntPtr hWnd, int x, int y)
        {
            _inputService.SendBackgroundMouseClick(hWnd, x, y, true);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        public void ForceResizeTo1080p(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (!GetClientRect(hwnd, out RECT clientRect) || !GetWindowRect(hwnd, out RECT windowRect)) return;

            int clientWidth = clientRect.Right - clientRect.Left;
            int clientHeight = clientRect.Bottom - clientRect.Top;
            if (clientWidth == 1920 && clientHeight == 1080) return;

            int extraWidth = (windowRect.Right - windowRect.Left) - clientWidth;
            int extraHeight = (windowRect.Bottom - windowRect.Top) - clientHeight;

            int targetWindowWidth = 1920 + extraWidth;
            int targetWindowHeight = 1080 + extraHeight;

            int currentWidth = windowRect.Right - windowRect.Left;
            int currentHeight = windowRect.Bottom - windowRect.Top;
            int centerX = windowRect.Left + currentWidth / 2;
            int centerY = windowRect.Top + currentHeight / 2;

            int targetX = centerX - targetWindowWidth / 2;
            int targetY = centerY - targetWindowHeight / 2;

            if (targetX < 0) targetX = 0;
            if (targetY < 0) targetY = 0;

            SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, targetWindowWidth, targetWindowHeight, SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }
}
