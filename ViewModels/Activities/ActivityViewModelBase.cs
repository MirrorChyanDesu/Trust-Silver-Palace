using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Services;
using TrustSP.Services.Activities;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Activities
{
    /// <summary>
    /// 活动页 VM 基类：只持有状态徽章 + 开始/停止命令。
    /// 日志统一走项目 ILogService（独立日志窗口），不在 VM/页面里自造日志区。
    /// </summary>
    public abstract partial class ActivityViewModelBase : ObservableObject, IDisposable
    {
        protected readonly IActivityAutomation Automation;
        protected readonly ILogService Log;
        private CancellationTokenSource? _cts;

        [ObservableProperty] private string _statusText = "待机";
        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private bool _dryRun;

        protected ActivityViewModelBase(IActivityAutomation automation, ILogService log, IDispatcherService dispatcher)
        {
            Automation = automation;
            Log = log;
            Dispatcher = dispatcher;
            Automation.StatusChanged += OnStatusChanged;
            StatusText = ActivityStatusText.ToDisplay(automation.Status);
        }

        /// <summary>界面线程入口。子类更新界面属性时用它，不要直接取 Application.Current。</summary>
        protected readonly IDispatcherService Dispatcher;

        private void OnStatusChanged(ActivityStatus status, string message)
        {
            // 状态只更新徽章；日志由 Service 侧写进 ILogService
            Dispatcher.BeginInvoke(() =>
            {
                StatusText = ActivityStatusText.ToDisplay(status);
                IsRunning = status == ActivityStatus.Running;
            });
        }

        /// <summary>子类把 dry-run 开关转发给自己的 Service。</summary>
        protected virtual void ApplyDryRun(bool value) { }

        partial void OnDryRunChanged(bool value) => ApplyDryRun(value);

        [RelayCommand]
        protected async Task Start()
        {
            if (IsRunning) return;
            // 引擎守卫：截图引擎未启动 → 弹项目统一的「启动错误」引导窗（StartErrorWindow）并中止启动
            if (!EngineGuard.EnsureReady()) return;
            _cts = new CancellationTokenSource();
            try
            {
                await Automation.StartAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                // 任务被取消（TaskCanceledException 继承自它）：静默收尾并自动停止活动
                Stop();
            }
            catch (Exception ex)
            {
                Log.LogError($"[活动] {Automation.ActivityKey} 启动运行异常 → 自动停止 | 异常={ex.GetType().FullName}: {ex.Message}");
                if (ex.InnerException != null) Log.LogError($"[活动] 内部异常原因: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}");
                if (!string.IsNullOrEmpty(ex.StackTrace)) Log.LogError($"[活动] 异常堆栈: {ex.StackTrace.Replace("\r\n", " | ")}");
                Stop();
            }
        }

        [RelayCommand]
        protected void Stop()
        {
            Automation.Stop();
            try { _cts?.Cancel(); } catch { }
        }

        public virtual void Dispose()
        {
            Automation.StatusChanged -= OnStatusChanged;
            try { _cts?.Cancel(); } catch { }
            _cts?.Dispose();
        }
    }
}
