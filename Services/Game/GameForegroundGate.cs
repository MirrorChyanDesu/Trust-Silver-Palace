using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Game
{
    /// <summary>
    /// 前台闸门：
    /// **只在【物理点击】驱动下生效**——物理点击靠真实光标 + 前台窗口决定落点，失焦点下去会点到别的程序。
    /// 通用点击 / 后台点击走窗口消息，不依赖前台，闸门直接放行（不暂停）。
    /// 需要暂停时，任务在 <see cref="WaitAsync"/> 里原地挂起，**不停止任务**；
    /// 玩家把焦点还给游戏后自动放行，任务从当前这一行走下去（ESC 次数、步骤进度都不丢）。
    /// </summary>
    /// <remarks>
    /// [为什么不在 InputRouter 里拦] 那个是旧代码，本轮不动；闸门由新代码在"取帧/按键之前"显式调用。
    /// [为什么不抛异常] 抛异常会让上层走失败/重放分支，等于变相重启任务。
    /// </remarks>
    public sealed class GameForegroundGate
    {
        /// <summary>闸门轮询间隔。</summary>
        private const int PollMs = 300;

        /// <summary>等待期间打日志的间隔（避免刷屏）。</summary>
        private const int LogEveryMs = 5000;

        private readonly AutomationService _automation;
        private readonly IInputRouter _router;
        private readonly ILogService _log;

        /// <summary>0=无人等待 1=已有任务在等待（只让第一个打"开始等待"，避免多任务刷屏）。</summary>
        private int _waitingLogged;

        public GameForegroundGate(AutomationService automation, IInputRouter router, ILogService log)
        {
            _automation = automation;
            _router = router;
            _log = log;
        }

        /// <summary>当前驱动是否依赖前台：只有物理点击（真光标 + SendInput）依赖。</summary>
        public bool RequiresForeground => _router.CurrentDrive == InputDriveType.Physical;

        /// <summary>
        /// 是否可以安全操作：不依赖前台的驱动恒为 true；物理点击要求游戏窗口在前台。
        /// 未绑定窗口时返回 false（由调用方自行判空处理）。
        /// </summary>
        public bool IsForeground
        {
            get
            {
                if (!RequiresForeground) return true;

                var hwnd = _automation.CurrentHwnd;
                if (hwnd == IntPtr.Zero) return false;
                return NativeMethods.GetForegroundWindow() == hwnd;
            }
        }

        /// <summary>
        /// 物理点击且游戏失焦时原地等待；其它驱动 / 已在前台时立即返回。
        /// 未绑定游戏窗口时不拦（返回，由调用方的空窗口检查负责报错）。
        /// </summary>
        public async Task WaitAsync(CancellationToken token)
        {
            if (!RequiresForeground) return;
            if (_automation.CurrentHwnd == IntPtr.Zero) return;
            if (IsForeground) return;

            bool first = Interlocked.Exchange(ref _waitingLogged, 1) == 0;
            if (first)
                _log.LogWarning("[前台闸门] 游戏不在前台，任务原地暂停，等待玩家回到游戏…（不停止任务）");

            var sw = Stopwatch.StartNew();
            long lastLogMs = 0;

            try
            {
                while (!IsForeground)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(PollMs, token).ConfigureAwait(false);

                    if (sw.ElapsedMilliseconds - lastLogMs >= LogEveryMs)
                    {
                        lastLogMs = sw.ElapsedMilliseconds;
                        _log.LogDebug($"[前台闸门] 已暂停等待 {sw.Elapsed.TotalSeconds:F0}s，仍在等游戏回到前台");
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _waitingLogged, 0);
            }

            _log.LogInfo($"[前台闸门] 游戏已回到前台，任务继续（暂停 {sw.Elapsed.TotalSeconds:F1}s）");

            // 等待状态一律清除：不管是不是"第一个等待者"，提示窗都必须收掉。
            // 漏收的话屏幕上会留一个"任务已暂停"，玩家以为任务死了。
            Views.Windows.TaskPausedWindow.CloseIfOpen();
        }
    }
}
