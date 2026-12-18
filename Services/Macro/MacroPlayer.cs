using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers;
using TrustSP.Models.Macro; // 解决找不到 MacroEventType
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Macro
{
    public class MacroPlayer
    {
        private CancellationTokenSource? _cts;
        private readonly IPositionService? _positionService;
        private readonly ILogService? _log;

        public MacroPlayer(IPositionService? positionService = null, ILogService? logService = null)
        {
            _positionService = positionService;
            _log = logService;
        }

        public bool IsPlaying { get; private set; }

        /// <summary>
        /// 回放宏。externalToken 取消时立即停止并释放所有按键；无令牌时只能由 Stop() 停止。
        /// 已有回放在进行时抛 InvalidOperationException，避免静默跳过导致调用方误判成功。
        /// </summary>
        public async Task PlayAsync(MacroFile macro, IntPtr targetHwnd, int gameWidth, int gameHeight,
            CancellationToken externalToken = default)
        {
            if (IsPlaying) throw new InvalidOperationException("宏正在回放中，请先停止当前回放");
            if (macro == null) throw new ArgumentNullException(nameof(macro));
            if (macro.Info == null || macro.Info.Width <= 0 || macro.Info.Height <= 0)
                throw new InvalidOperationException("宏文件缺少有效的画面尺寸信息，无法按窗口缩放回放");
            if (gameWidth <= 0 || gameHeight <= 0)
                throw new InvalidOperationException("当前游戏窗口尺寸无效，无法回放宏");

            // [位置门控] 必须在任何输入注入之前判定
            var gate = PositionGate.CheckStart(macro, _positionService);
            if (!gate.Allowed)
                throw new InvalidOperationException(gate.Message);
            if (gate.Verdict == GateVerdict.Skipped)
                _log?.LogTrace($"[回放门控] {gate.Message}");
            else
                _log?.Log($"[回放门控] {gate.Message}");

            IsPlaying = true;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _cts.Token;

            double scaleX = (double)gameWidth / macro.Info.Width;
            double scaleY = (double)gameHeight / macro.Info.Height;

            var gateMode = macro.Info?.PositionGate ?? PositionGateMode.Off;
            var gateRadius = macro.Info?.PositionGateRadiusCm ?? 300;
            var gateEvery = Math.Max(1, macro.Info?.PositionGateCheckEvery ?? 20);

            await Task.Run(async () =>
            {
                Win32Input.timeBeginPeriod(1);
                var sw = Stopwatch.StartNew();
                try
                {
                    // [时代判断] 预扫描：这份宏是"UI 时代 + 游戏视角时代"的拼接。
                    // 游戏时代的点击坐标是光标被锁视角钉在边缘的垃圾值（如 (1,446)），
                    // 点击前的绝对校准会把光标硬拽过去 → 游戏当成甩鼠标 → 镜头抽动。
                    // 判据：最近一次鼠标移动是 MoveBy（相对增量）→ 该点击处于游戏时代 → 不做绝对校准。
                    // 向后兼容：旧宏没有 MoveBy → lastMoveBy 恒 -1 → 校准行为不变。
                    var skipAbsCalib = new HashSet<int>();   // 点击前不做绝对校准的事件索引
                    var skipEvents = new HashSet<int>();     // 整条跳过的事件索引
                    int lastMoveBy = -1, lastMoveTo = -1;
                    for (int i = 0; i < macro.MacroEvents.Count; i++)
                    {
                        var ev = macro.MacroEvents[i];
                        if (ev.Type == MacroEventType.MouseMoveTo)
                        {
                            lastMoveTo = i;
                            // 紧跟(≤50ms) MoveBy 的 MoveTo = 通道切换漏网（游戏重置光标到中心），整条跳过
                            if (i + 1 < macro.MacroEvents.Count
                                && macro.MacroEvents[i + 1].Type == MacroEventType.MouseMoveBy
                                && macro.MacroEvents[i + 1].Time - ev.Time <= 50)
                                skipEvents.Add(i);
                        }
                        else if (ev.Type == MacroEventType.MouseMoveBy) lastMoveBy = i;
                        else if (ev.Type is MacroEventType.MouseDown or MacroEventType.MouseUp)
                        {
                            // 最近一次鼠标移动是 MoveBy → 游戏时代，坐标为贴边垃圾值，不做绝对校准
                            if (lastMoveBy > lastMoveTo) skipAbsCalib.Add(i);
                        }
                    }

                    int posEventCount = 0;
                    for (int evIdx = 0; evIdx < macro.MacroEvents.Count; evIdx++)
                    {
                        if (skipEvents.Contains(evIdx)) continue;
                        var e = macro.MacroEvents[evIdx];
                        if (token.IsCancellationRequested) break;
                        long targetTime = e.Time;

                        while (sw.ElapsedMilliseconds < targetTime)
                        {
                            long remain = targetTime - sw.ElapsedMilliseconds;
                            if (remain > 15) await Task.Delay(1, token);
                            else if (remain > 1) Thread.Sleep(1);
                            else Thread.SpinWait(50);
                        }

                        if (token.IsCancellationRequested) break;

                        // [位置门控·全程] 每隔 N 个带坐标事件比对一次；漂移超 2 倍容差 → 中止
                        if (gateMode == PositionGateMode.Continuous && e.Position != null)
                        {
                            if (++posEventCount % gateEvery == 0 && _positionService is { IsRunning: true })
                            {
                                var now = _positionService.Latest;
                                if (now != null)
                                {
                                    double d = PositionGate.DistanceCm(now, e.Position);
                                    if (d > gateRadius * 2)
                                    {
                                        _log?.Log($"[回放门控] 位置漂移 {d:F0}cm，超过 {gateRadius * 2:F0}cm，中止回放并释放按键");
                                        _cts!.Cancel();      // 走统一收摊：finally 释放按键，循环后 ThrowIfCancellationRequested 抛 OCE
                                        break;
                                    }
                                }
                            }
                        }

                        ExecuteEvent(e, scaleX, scaleY, targetHwnd, absCalib: !skipAbsCalib.Contains(evIdx));
                    }
                    token.ThrowIfCancellationRequested();
                }
                finally
                {
                    Win32Input.timeEndPeriod(1);
                    IsPlaying = false;
                    _cts?.Dispose();
                    _cts = null;
                    ReleaseAllKeys(macro);
                }
            }, token);
        }

        private void ExecuteEvent(MacroEvent e, double scaleX, double scaleY, IntPtr hwnd, bool absCalib = true)
        {
            switch (e.Type)
            {
                case MacroEventType.KeyDown:
                    if (e.KeyCode.HasValue) Win32Input.KeyDown(e.KeyCode.Value);
                    break;
                case MacroEventType.KeyUp:
                    if (e.KeyCode.HasValue) Win32Input.KeyUp(e.KeyCode.Value);
                    break;
                case MacroEventType.MouseDown:
                    if (absCalib) MoveCursorTo(e, scaleX, scaleY, hwnd);   // UI 时代点击前绝对校准；游戏时代跳过
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, true);
                    break;
                case MacroEventType.MouseUp:
                    if (absCalib) MoveCursorTo(e, scaleX, scaleY, hwnd);   // 同上
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, false);
                    break;
                case MacroEventType.MouseWheel:
                    if (e.MouseY.HasValue) Win32Input.MouseWheel(e.MouseY.Value);
                    break;
                case MacroEventType.MouseMoveTo:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                    {
                        int targetX = (int)(e.MouseX.Value * scaleX);
                        int targetY = (int)(e.MouseY.Value * scaleY);
                        var pt = new Win32Input.POINT { X = targetX, Y = targetY };
                        Win32Input.ClientToScreen(hwnd, ref pt);
                        Win32Input.MouseMoveAbsolute(pt.X, pt.Y);
                    }
                    break;
                case MacroEventType.MouseMoveBy:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                        Win32Input.MouseMoveRelative(e.MouseX.Value, e.MouseY.Value);
                    break;
            }
        }

        private static void MoveCursorTo(MacroEvent e, double scaleX, double scaleY, IntPtr hwnd)
        {
            if (!e.MouseX.HasValue || !e.MouseY.HasValue) return;
            var pt = new Win32Input.POINT
            {
                X = (int)(e.MouseX.Value * scaleX),
                Y = (int)(e.MouseY.Value * scaleY)
            };
            Win32Input.ClientToScreen(hwnd, ref pt);
            Win32Input.MouseMoveAbsolute(pt.X, pt.Y);
        }

        public void Stop()
        {
            var cts = _cts;
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void ReleaseAllKeys(MacroFile macro)
        {
            var keys = macro.MacroEvents.Where(x => x.Type == MacroEventType.KeyDown).Select(x => x.KeyCode).Distinct();
            var btns = macro.MacroEvents.Where(x => x.Type == MacroEventType.MouseDown).Select(x => x.MouseButton).Distinct();
            foreach (var k in keys) if (k.HasValue) Win32Input.KeyUp(k.Value);
            foreach (var b in btns) if (b != null) Win32Input.MouseClick(b, false);
        }
    }
}