using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TrustSP.Services;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 开发者工具箱 VM —— 预览循环部分。
    /// 职责：实时预览的挂起/恢复（原因位 + 代际号）、窗口生命周期、编辑器【截图】按钮事件挂钩、冻结开关。
    /// 字段全部声明在 DevToolsWindowViewModel.cs。
    /// </summary>
    public partial class DevToolsWindowViewModel : ObservableObject
    {
        // ============ 预览循环:挂起原因位 + 代际号 ============

        /// <summary>预览当前是否因「自动保存连拍 / 图像编辑器打开」被挂起。</summary>
        private bool IsPreviewSuspended => Volatile.Read(ref _pauseLiveReason) != 0;

        /// <summary>挂起预览(可多个来源叠加)。自动保存连拍、图像编辑器打开都会置位。</summary>
        private void SuspendPreview(int reason)
        {
            // 字段去掉了 volatile 修饰符,内存语义完全由 Volatile.* 提供 → 不再触发 CS0420
            int old = Volatile.Read(ref _pauseLiveReason);
            if ((old & reason) != 0) return;
            int now = old | reason;
            Volatile.Write(ref _pauseLiveReason, now);
            if (now != 0)
            {
                StopLive();
                _log.LogDebug($"[工具箱] 预览已挂起(原因位 0x{reason:X})");
            }
        }

        /// <summary>解除挂起;所有原因都解除且用户开关仍开着时,自动恢复预览。</summary>
        private void ResumePreview(int reason)
        {
            int old = Volatile.Read(ref _pauseLiveReason);
            if ((old & reason) == 0) return;
            int now = old & ~reason;
            Volatile.Write(ref _pauseLiveReason, now);
            if (now == 0)
            {
                _log.LogDebug($"[工具箱] 预览挂起已全部解除(原因位 0x{reason:X})，按用户开关恢复");
                if (IsLive && !IsFrozen) StartLive();
            }
        }

        /// <summary>编辑器打开/关闭(service 侧窗口事件转发)。挂起期间不再抓帧,避免与编辑器抢 UI 线程。
        /// 打开时顺带挂上编辑器【截图】按钮的事件;关闭时摘除。</summary>
        public void OnEditorVisibilityChanged(bool isOpen)
        {
            if (isOpen)
            {
                SuspendPreview(PauseReasonEditorOpen);
                HookEditorCaptureButton(); // 编辑器打开 → 订阅它的【截图】按钮
            }
            else
            {
                ResumePreview(PauseReasonEditorOpen);
                UnhookEditorCaptureButton(); // 编辑器关闭 → 摘除订阅,避免事件持有已关闭窗口
            }
        }

        // ============ 编辑器内【截图】按钮 ============

        /// <summary>编辑器已打开 → 订阅它的 CaptureRequested。
        /// 编辑器窗口实例每次关闭都会销毁、重开会新建,所以每次打开都要重新挂(用引用判重防重复订阅)。</summary>
        private void HookEditorCaptureButton()
        {
            var win = Application.Current?.Windows
                .OfType<TrustSP.Views.ImageEditorWindow>()
                .FirstOrDefault(w => w.IsVisible);
            if (win == null)
            {
                _log.LogDebug("[工具箱] 编辑器截图按钮挂钩：未找到可见编辑器窗口（若窗口尚未 Show 完成属时序问题，按钮会无响应）");
                return;
            }
            if (ReferenceEquals(_captureHookedEditor, win)) return;
            UnhookEditorCaptureButton();
            _captureHookedEditor = win;
            win.CaptureRequested += OnEditorCaptureRequested;
            _log.LogDebug("[工具箱] 编辑器截图按钮挂钩：已订阅 CaptureRequested");
        }

        /// <summary>编辑器关闭 → 摘除 CaptureRequested 订阅。</summary>
        private void UnhookEditorCaptureButton()
        {
            if (_captureHookedEditor == null) return;
            _captureHookedEditor.CaptureRequested -= OnEditorCaptureRequested;
            _captureHookedEditor = null;
            _log.LogDebug("[工具箱] 编辑器截图按钮挂钩：已摘除 CaptureRequested");
        }

        /// <summary>编辑器【截图】按钮:抓最新游戏帧 → 载入编辑器(替换当前画布)。
        /// 与面板【截图】不同:无视「自动保存」开关——用户明确要在编辑器里看到新画面,必须回载编辑器。</summary>
        private void OnEditorCaptureRequested()
        {
            _log.LogDebug("[工具箱] 编辑器内【截图】按钮触发");
            if (!EngineGuard.EnsureReady())
            {
                _log.LogDebug("[工具箱] 编辑器内【截图】：引擎未就绪，已弹启动提示，跳过抓帧");
                return;
            }
            CaptureLatestToEditor(); // Capture.cs:抓帧 → 记为最近截图 → Show(m) 载入编辑器
        }

        // ============ 预览循环启停 ============

        private void StartLive()
        {
            if (!_windowShown || IsPreviewSuspended) return; // 窗口没开 / 处于挂起态:不启动
            StopLive();
            _liveCts = new CancellationTokenSource();
            var token = _liveCts.Token;
            int gen = Interlocked.Increment(ref _liveGeneration); // 本循环代际:被后启的循环顶替后自行退出
            int interval = Math.Clamp(PreviewIntervalMs, MinIntervalMs, MaxIntervalMs);
            _ = Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    // 代际失效(被 StopLive 或新循环顶替)/ 挂起 / 窗口已关 → 退出,避免多个循环并发抢 UI 线程
                    if (Volatile.Read(ref _liveGeneration) != gen || IsPreviewSuspended || !_windowShown) break;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try { GrabOneFrame(live: true); } catch { }
                    int delay = interval - (int)sw.ElapsedMilliseconds;
                    if (delay > 1)
                    {
                        try
                        {
                            if (token.WaitHandle.WaitOne(delay)) break;
                        }
                        catch (ObjectDisposedException) { break; } // StopLive() 已 Cancel+Dispose CTS → 正常退出路径,不是错误
                    }
                }
            }, token);
        }

        private void StopLive()
        {
            Interlocked.Increment(ref _liveGeneration); // 代际自增:在跑的那一循环下一轮立刻发现已失效
            _liveCts?.Cancel();
            _liveCts?.Dispose();
            _liveCts = null;
        }

        // ============ 窗口生命周期 ============

        public void OnWindowActivated()
        {
            if (IsLive && !IsFrozen) StartLive();
        }

        /// <summary>窗口打开(layout 侧在 Loaded 时调用):此时才允许抓帧。</summary>
        public void OnWindowOpened()
        {
            _windowShown = true;
            if (IsLive && !IsFrozen) StartLive();
        }

        public void OnWindowClosed()
        {
            _windowShown = false;
            // 框选拖框中直接关窗：走取消路径恢复拖框前的 IsFrozen，
            // 否则冻结位残留 true，重新打开窗口会停留在冻结状态
            if (_regionBase != null) CancelRegionCapture();
            StopLive();
            SavePicksNow();
            _magnifier.Hide();
            _regionBase?.Dispose();
            _regionBase = null;
            lock (_wbGate) { _wbCache = null; }
            lock (_bgraLock) { _bgraMat?.Dispose(); _bgraMat = null; }
            Mat? last;
            lock (_lastCaptureLock) { last = _lastCapture; _lastCapture = null; }
            last?.Dispose();
            // 放大镜工作 Mat 一并释放
            _magMat?.Dispose(); _magMat = null;
            _magBigMat?.Dispose(); _magBigMat = null;
            // _frame 在 UI 线程重建(见 GrabOneFrame),清理也要回 UI 线程
            var app = Application.Current?.Dispatcher;
            if (app == null || app.CheckAccess())
            {
                _frame?.Dispose(); _frame = null;
            }
            else
                app.BeginInvoke(new Action(() => { _frame?.Dispose(); _frame = null; }));
        }

        // ============ 冻结开关 ============

        [RelayCommand]
        private void ToggleFreeze() => IsFrozen = !IsFrozen;
    }
}
