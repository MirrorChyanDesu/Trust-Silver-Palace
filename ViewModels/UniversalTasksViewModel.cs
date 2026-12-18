using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustSP.Services.Activities;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Activities;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 万能事务容器 VM：持有 4 个活动子 VM（直接作为卡片项），
    /// 视图用 ListBox + DataTemplate 按 VM 类型匹配对应卡片视图。
    /// </summary>
    public partial class UniversalTasksViewModel : ObservableObject
    {
        public ObservableCollection<ActivityViewModelBase> ActivityCards { get; } = new();

        public UniversalTasksViewModel(CoffeeWorkshopViewModel coffee, ILogService log, IDispatcherService dispatcher)
        {
            ActivityCards.Add(coffee);
            // 3 个占位活动：无外部依赖，直接构造，避免同类型多实例 DI 歧义
            ActivityCards.Add(new PlaceholderActivityViewModel(
                new PlaceholderActivityService("RoyalRiding", "皇家骑术竞技赛", log), "皇家骑术竞技赛", log, dispatcher));
            ActivityCards.Add(new PlaceholderActivityViewModel(
                new PlaceholderActivityService("RedVineChess", "红藤秘弈", log), "红藤秘弈", log, dispatcher));
            ActivityCards.Add(new PlaceholderActivityViewModel(
                new PlaceholderActivityService("HighRiskInvestigation", "侦破高危人员", log), "侦破高危人员", log, dispatcher));
        }
    }
}
