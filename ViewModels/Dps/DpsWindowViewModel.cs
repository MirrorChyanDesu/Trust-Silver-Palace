using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Dps
{
    /// <summary>
    /// DPS 窗口编排：视图切换 + 引擎状态联动。
    /// 导航规则：
    ///   风险页 ⇄ 主面板：由抓包状态驱动；
    ///   详情：固定从主面板进入，返回目标永远是主面板（不记录，杜绝"返回到自己"）；
    ///   设置：唯一覆盖层，记录进入前的页面，返回时恢复。
    /// </summary>
    public sealed class DpsWindowViewModel : ObservableObject, IDisposable
    {
        private readonly IDpsCoreService _core;
        private readonly IDispatcherService _dispatcherService;

        private object? _currentView;
        private object? _settingsReturn;   // 设置页：记录"从哪个页面进来的"
        private string? _lastStatus;       // 只在抓包状态"变化"时导航，防止周期性推送把用户踢出设置/详情

        public DpsRiskViewModel Risk { get; }
        public DpsDashboardViewModel Dashboard { get; }
        public DpsCharacterDetailViewModel Detail { get; }
        public DpsSettingsViewModel Settings { get; }

        public object? CurrentView
        {
            get => _currentView;
            private set => SetProperty(ref _currentView, value);
        }

        public IRelayCommand ShowSettingsCommand { get; }

        public DpsWindowViewModel(
            IDpsCoreService core,
            DpsRiskViewModel risk,
            DpsDashboardViewModel dashboard,
            DpsCharacterDetailViewModel detail,
            DpsSettingsViewModel settings,
            IDispatcherService dispatcherService)
        {
            _core = core;
            _dispatcherService = dispatcherService;
            Risk = risk;
            Dashboard = dashboard;
            Detail = detail;
            Settings = settings;

            ShowSettingsCommand = new RelayCommand(ShowSettings);
            CurrentView = Risk;

            // 风险页启动成功 → 主面板
            Risk.CaptureStarted += () => DpsDispatcher.Run(_dispatcherService, () => CurrentView = Dashboard);

            // 榜单点击角色 → 详情（不记录返回目标，详情的返回规则是固定的）
            Dashboard.CharacterSelected += charId => DpsDispatcher.Run(_dispatcherService, () =>
            {
                Detail.Load(charId);
                CurrentView = Detail;
            });

            // ↻ 清空数据：UI 侧已在 Dashboard.ClearData() 清零，这里同步清引擎账本，
            // 否则下一秒推送会把 _ledger 里的旧累计值带回来。
            Dashboard.ClearRequested += () => _ = ClearEngineBattleAsync();

            // 覆盖层返回
            Detail.CloseRequested += () => DpsDispatcher.Run(_dispatcherService, CloseDetail);
            Settings.CloseRequested += () => DpsDispatcher.Run(_dispatcherService, CloseSettings);

            // 引擎状态兜底（异常停止时弹回风险页）
            _core.CaptureStatusReceived += OnCaptureStatusReceived;
        }

        /// <summary>DpsWindowService 在 Show 之前调用。</summary>
        public void OnWindowShown()
        {
            _settingsReturn = null;
            CurrentView = _core.IsCaptureRunning ? Dashboard : Risk;
            if (!_core.IsCaptureRunning) Risk.EnsureDetectedAsync();
        }

        /// <summary>窗口关闭 = 停止抓包（当前决策；若想后台保留抓包，删掉 StopCoreAsync 调用即可）。</summary>
        public void OnWindowClosed()
        {
            _ = StopCoreAsync();
            DpsDispatcher.Run(_dispatcherService, () =>
            {
                _settingsReturn = null;
                CurrentView = Risk;
            });
        }

        /// <summary>详情返回：永远回主面板（抓包已停则回风险页）。</summary>
        private void CloseDetail()
        {
            CurrentView = _core.IsCaptureRunning ? Dashboard : Risk;
        }

        /// <summary>设置返回：恢复进入前的页面；若那页已失效（抓包停了）则回风险页。</summary>
        private void CloseSettings()
        {
            var target = _settingsReturn;
            _settingsReturn = null;

            if ((target == Dashboard || target == Detail) && !_core.IsCaptureRunning)
            {
                target = Risk;
            }

            CurrentView = target ?? Risk;
        }

        private void ShowSettings()
        {
            if (CurrentView == Settings) return;
            _settingsReturn = CurrentView;
            CurrentView = Settings;
        }

        private void OnCaptureStatusReceived(DpsCaptureStatusDto status)
        {
            DpsDispatcher.Run(_dispatcherService, () =>
            {
                var s = status.Status ?? string.Empty;

                // 周期性重复推送（状态没变）不导航
                if (string.Equals(s, _lastStatus, StringComparison.OrdinalIgnoreCase)) return;
                _lastStatus = s;

                if (string.Equals(s, "running", StringComparison.OrdinalIgnoreCase))
                {
                    // 只在"刚启动"时从风险页切到主面板；
                    // 不把用户从设置/详情里强行拉回主面板
                    if (ReferenceEquals(CurrentView, Risk)) CurrentView = Dashboard;
                }
                else if (string.Equals(s, "stopped", StringComparison.OrdinalIgnoreCase))
                {
                    // 停止：除设置页外一律回风险页（设置页允许用户自己退）
                    if (!ReferenceEquals(CurrentView, Settings) && !ReferenceEquals(CurrentView, Risk))
                    {
                        _settingsReturn = null;
                        CurrentView = Risk;
                    }
                }
            });
        }

        private async Task StopCoreAsync()
        {
            try { await _core.StopCaptureAsync(CancellationToken.None); }
            catch { /* 退出路径不抛异常 */ }
        }

        private async Task ClearEngineBattleAsync()
        {
            try { await _core.ResetBattleAsync(CancellationToken.None); }
            catch { /* 清空失败不影响 UI 已清零的状态 */ }
        }

        public void Dispose()
        {
            _core.CaptureStatusReceived -= OnCaptureStatusReceived;
        }
    }
}
