using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers;
using TrustSP.Models;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Game
{
    /// <summary>
    /// 鼠标被抢走守卫。
    /// 任务运行期间，游戏窗口不在前台超过 <see cref="LostDebounceMs"/> 记为一次"被抢走"：
    /// 前 N 次（<see cref="AppConfig.MouseStealPauseThreshold"/>）静默等待玩家回来，
    /// 超过 N 次弹置顶窗提示「xx任务已暂停」——**只提示，不停止任务**。
    /// 真正的"暂停"由 <see cref="GameForegroundGate"/> 完成：任务原地挂在等待里，前台回来自动继续。
    /// </summary>
    /// <remarks>
    /// [为什么不停任务] 停掉后只能从头重跑（工程没有暂停栈），玩家回来反而丢了进度。
    /// [为什么用前台判定] 后台注入的点击不受光标影响，真正的问题是玩家改了游戏状态、剧本和画面对不上。
    /// </remarks>
    public sealed class MouseStealGuardService : IDisposable
    {
        /// <summary>轮询间隔：400ms 足够快，又不至于把 UI 线程吵起来。</summary>
        private const int PollMs = 400;

        /// <summary>持续失焦超过这个时长才算一次"被抢走"，避免 Alt+Tab 抖动被计数。</summary>
        private const int LostDebounceMs = 1200;

        /// <summary>两次弹窗的最小间隔，防止玩家一直不回来导致反复弹。</summary>
        private const int NotifyCooldownSec = 30;

        private readonly AutomationService _automation;
        private readonly IInputRouter _router;
        private readonly IConfigService _config;
        private readonly ILogService _log;

        private CancellationTokenSource? _cts;
        private int _started;

        private DateTime _lostSince = DateTime.MinValue;
        private bool _countedThisLoss;
        private int _stealCount;
        private DateTime _lastPauseAt = DateTime.MinValue;
        private InputDriveType? _lastLoggedDrive;

        public MouseStealGuardService(AutomationService automation, IInputRouter router, IConfigService config, ILogService log)
        {
            _automation = automation;
            _router = router;
            _config = config;
            _log = log;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => LoopAsync(_cts.Token));
            _log.LogInfo("[鼠标守卫] 已启动（任务运行时监测游戏窗口前台状态）");
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(PollMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    _log.LogDebug($"[鼠标守卫] 轮询异常（已忽略）: {ex.Message}");
                }
            }
        }

        private void Tick()
        {
            var cfg = _config.Load();

            // 只有【物理点击】才依赖前台：真光标 + SendInput，失焦点下去会点到玩家正在用的程序。
            // 通用点击（FakeForeground + ScanCode）/ 后台点击（PostMessage）不依赖前台，失焦照常跑。
            if (_router.CurrentDrive != InputDriveType.Physical)
            {
                if (_lastLoggedDrive != _router.CurrentDrive)
                {
                    _lastLoggedDrive = _router.CurrentDrive;
                    _log.LogInfo($"[鼠标守卫] 当前驱动「{_router.CurrentDrive.ToConfigString()}」不依赖前台，失焦不暂停任务");
                }
                ResetQuietly();
                return;
            }
            _lastLoggedDrive = InputDriveType.Physical;

            // 没开开关、或没有任务在跑：计数归零，什么都不做
            if (!cfg.MouseStealGuardEnabled || TaskRuntimeRegistry.Count == 0)
            {
                ResetQuietly();
                return;
            }

            var hwnd = _automation.CurrentHwnd;
            if (hwnd == IntPtr.Zero)
            {
                ResetQuietly();
                return;
            }

            bool inForeground = NativeMethods.GetForegroundWindow() == hwnd;
            if (inForeground)
            {
                // 玩家回到了游戏：结束这次失焦计时，下一次失焦重新算一次
                _lostSince = DateTime.MinValue;
                _countedThisLoss = false;
                return;
            }

            if (_lostSince == DateTime.MinValue)
            {
                _lostSince = DateTime.UtcNow;
                _log.LogDebug($"[鼠标守卫] 游戏窗口失去前台，开始计时（当前前台：{ActiveProcessName()}）");
                return;
            }

            if (_countedThisLoss) return;
            if ((DateTime.UtcNow - _lostSince).TotalMilliseconds < LostDebounceMs) return;

            _countedThisLoss = true;
            _stealCount++;

            int threshold = Math.Max(0, cfg.MouseStealPauseThreshold);
            if (_stealCount <= threshold)
            {
                _log.LogWarning($"[鼠标守卫] 第 {_stealCount}/{threshold} 次被抢走鼠标，静默等待玩家回到游戏");
                return;
            }

            _ = NotifyPausedAsync(_stealCount);
        }

        /// <summary>超过阈值：只弹「xx任务已暂停」提示，不停止任务（任务已被前台闸门原地挂起）。</summary>
        private Task NotifyPausedAsync(int stealCount)
        {
            if ((DateTime.UtcNow - _lastPauseAt).TotalSeconds < NotifyCooldownSec)
            {
                _log.LogDebug($"[鼠标守卫] 第 {stealCount} 次被抢走，但距上次提示不足 {NotifyCooldownSec}s，不再重复弹窗");
                return Task.CompletedTask;
            }
            _lastPauseAt = DateTime.UtcNow;

            var names = CollectRunningTaskNames();
            string joined = names.Length == 0 ? "当前" : string.Join("、", names);

            _log.LogWarning($"[鼠标守卫] 连续第 {stealCount} 次被抢走鼠标，任务已原地暂停：{joined}（回到游戏后自动继续）");

            _stealCount = 0;   // 提示后重新计数

            Views.Windows.TaskPausedWindow.ShowFor(joined, autoResume: true);
            _log.LogInfo($"[鼠标守卫] 已弹出置顶提示：{joined}任务已暂停，回到游戏后自动继续");
            return Task.CompletedTask;
        }

        /// <summary>当前在跑的任务名（账本里注册的 TaskName）。</summary>
        private static string[] CollectRunningTaskNames()
        {
            try
            {
                return TaskRuntimeRegistry.Snapshot()
                    .Select(t => t.TaskName)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct()
                    .ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>当前前台窗口的进程名（只用于日志，取不到就返回 Unknown）。</summary>
        private static string ActiveProcessName()
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return "Unknown";
                NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == 0) return "Unknown";
                using var p = Process.GetProcessById((int)pid);
                return p.ProcessName;
            }
            catch
            {
                return "Unknown";
            }
        }

        private void ResetQuietly()
        {
            _lostSince = DateTime.MinValue;
            _countedThisLoss = false;
            _stealCount = 0;
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            _cts?.Dispose();
            _cts = null;
        }
    }
}
