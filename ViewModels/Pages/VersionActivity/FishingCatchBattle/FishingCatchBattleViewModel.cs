using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.SpearFish;

namespace TrustSP.ViewModels.Pages.VersionActivity.FishingCatchBattle
{
    /// <summary>
    /// 鱼获大作战子页 VM：执行状态/启停全在 SpearFishRunner（Singleton），
    /// XAML 直接绑 Runner.IsRunning / Runner.ToggleCommand——绑定随 View 生命周期释放，无事件挂留。
    /// 捕鱼次数与鱼池清空决策由 FishingCatchBattleConfig 持久化承载，Runner 与 UI 共用同一实例。
    /// </summary>
    public partial class FishingCatchBattleViewModel : ObservableObject
    {
        /// <summary>配置（与 Runner 共享同一实例，持久化到 AppConfig）。</summary>
        public FishingCatchBattleConfig Config { get; }

        /// <summary>执行器（Singleton）。关闭详情页后任务继续跑，重开页面状态自动回显。</summary>
        public SpearFishRunner Runner { get; }

        public FishingCatchBattleViewModel(SpearFishRunner runner, FishingCatchBattleConfig config)
        {
            Runner = runner;
            Config = config;
        }

        [RelayCommand]
        private void ClearFishCount() => Runner.ClearFishCount();
    }
}
