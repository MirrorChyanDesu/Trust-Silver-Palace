using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Services.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Activities;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 咖啡工坊 VM：状态/开始停止/单帧测试 + 自动领取奖励/运行次数/挑战次数统计。
    /// 不碰 Mat、不自己截图、不自造日志——全部委托 Service，日志走项目 ILogService。
    /// </summary>
    public partial class CoffeeWorkshopViewModel : ActivityViewModelBase
    {
        private readonly WorkshopAutomationService _workshop;

        /// <summary>是否自动领取奖励（默认领取）。</summary>
        [ObservableProperty] private bool _autoClaimReward = true;
        /// <summary>运行次数输入框文本（0=无限循环）。</summary>
        [ObservableProperty] private string _runLimitText = "0";
        /// <summary>启动时自动清空挑战次数统计。</summary>
        [ObservableProperty] private bool _autoClearStatsOnStart;
        /// <summary>已完成挑战次数（统计展示）。</summary>
        [ObservableProperty] private int _runCount;

        public CoffeeWorkshopViewModel(WorkshopAutomationService workshop, ILogService log)
            : base(workshop, log)
        {
            _workshop = workshop;
            _workshop.AutoClaimReward = AutoClaimReward;
            _workshop.RunLimit = 0;
            _workshop.AutoClearStatsOnStart = AutoClearStatsOnStart;
            _runCount = _workshop.RunCount;
            _workshop.RunCountChanged += HandleServiceRunCountChanged;
        }

        private void HandleServiceRunCountChanged(int value)
        {
            var app = System.Windows.Application.Current;
            if (app == null) { RunCount = value; return; }
            app.Dispatcher.BeginInvoke(new Action(() => RunCount = value));
        }

        partial void OnAutoClaimRewardChanged(bool value) => _workshop.AutoClaimReward = value;

        partial void OnRunLimitTextChanged(string value)
        {
            // 空/非法输入按 0（无限循环）处理；负数钳到 0
            if (!int.TryParse(value?.Trim(), out int n) || n < 0) n = 0;
            _workshop.RunLimit = n;
        }
        partial void OnAutoClearStatsOnStartChanged(bool value) => _workshop.AutoClearStatsOnStart = value;

        [RelayCommand]
        private void ClearStats() => _workshop.ClearRunStats();

        /// <summary>单帧识别测试：委托 Service 取截图引擎最新帧并分级写进项目日志。</summary>
        [RelayCommand]
        private void TestFrame() => _workshop.TestFrame();

        public override void Dispose()
        {
            _workshop.RunCountChanged -= HandleServiceRunCountChanged;
            base.Dispose();
        }
    }
}