using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using TrustSP.Models.Search;
using TrustSP.Models.VersionActivity;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.VersionActivity;
using TrustSP.ViewModels.Pages;
using TrustSP.Services.SpearFish;




namespace TrustSP.ViewModels.Pages
{
    /// <summary>左侧分类（与 XAML 里 RadioButton 的 CommandParameter 字符串一一对应）。</summary>
    public enum VersionActivityCategory
    {
        Favorites,
        Likes,
        Current,
        All,
        History,
    }

    /// <summary>
    /// 版本活动总页面 VM。
    /// 启动入口：列表行 QuickStart / 行内展开区按钮，均走 SpearFishRunner.Start/Stop。
    /// 交互模型：列表行内展开设置（替代旧详情页）。
    /// </summary>
    public partial class VersionActivityPageViewModel : ObservableObject, IDisposable, ISearchJumpTarget
    {
        private const int SearchDebounceMilliseconds = 250;

        /// <summary>route → 行内设置 View 类型（由 DI 解析创建，支持带参注入）。新活动在此加一行。</summary>
        private static readonly Dictionary<string, Type> RouteViewTypes =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["FishingCatchBattle"] = typeof(TrustSP.Views.Pages.VersionActivity.FishingCatchBattle.FishingCatchBattleView),
                ["ScarletGambit"] = typeof(TrustSP.Views.Pages.VersionActivity.ScarletGambit.ScarletGambitView),
            };

        private readonly IVersionActivityCatalogService _catalogService;
        private readonly IVersionActivityStateService _stateService;
        private readonly ILogService _logService;
        private readonly IServiceProvider _serviceProvider;

        private readonly SpearFishRunner _spearFishRunner;
        private CancellationTokenSource? _searchCts;
        private bool _disposed;

        private readonly List<VersionActivityItemViewModel> _orderedItems = new();
        private readonly Dictionary<string, VersionActivityItemViewModel> _itemsById =
            new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<VersionActivityItemViewModel> FilteredItems { get; } = new();

        [ObservableProperty]
        private VersionActivityCategory _selectedCategory = VersionActivityCategory.All;

        /// <summary>左侧「全部活动」是否选中（供 XAML 单选按钮同步高亮）。</summary>
        public bool IsCategoryAll => SelectedCategory == VersionActivityCategory.All;

        partial void OnSelectedCategoryChanged(VersionActivityCategory value)
            => OnPropertyChanged(nameof(IsCategoryAll));

        [ObservableProperty]
        private string _searchText = string.Empty;

        public bool ShowNoFavorites { get; private set; }
        public bool ShowNoLikes { get; private set; }
        public bool ShowNoSearchResult { get; private set; }
        public bool ShowNoActivities { get; private set; }

        public VersionActivityPageViewModel(
            IVersionActivityCatalogService catalogService,
            IVersionActivityStateService stateService,
            ILogService logService,
            IServiceProvider serviceProvider,
            SpearFishRunner spearFishRunner)
        {
            _catalogService = catalogService;
            _stateService = stateService;
            _logService = logService;
            _serviceProvider = serviceProvider;
            _spearFishRunner = spearFishRunner;
            _catalogService.CatalogChanged += OnCatalogChanged;
            _stateService.StateChanged += OnStateChanged; 
            RebuildItems();
        }

        private void OnCatalogChanged(object? sender, EventArgs e) => RebuildItems();

        private void OnStateChanged(object? sender, EventArgs e) => RefreshFiltered();


        private void RebuildItems()
        {
            foreach (var old in _itemsById.Values)
                old.Detach();

            _itemsById.Clear();
            _orderedItems.Clear();

            foreach (var info in _catalogService.Activities)
            {
                bool detailEnabled =
                    !string.IsNullOrWhiteSpace(info.Route)
                    && RouteViewTypes.ContainsKey(info.Route);

                var item = new VersionActivityItemViewModel(info, detailEnabled, _stateService, _logService, _spearFishRunner);

                // 行内展开内容：DI 解析视图（自带 DataContext），替代旧详情页
                if (detailEnabled)
                    item.SetSettingsContent(_serviceProvider.GetRequiredService(RouteViewTypes[info.Route]));

                _itemsById[info.Id] = item;
                _orderedItems.Add(item);
            }

            RefreshFiltered();
        }

        [RelayCommand]
        private void SelectCategory(string category)
        {
            if (Enum.TryParse(category, out VersionActivityCategory parsed))
                SelectedCategory = parsed;

            RefreshFiltered();
        }

        partial void OnSearchTextChanged(string value)
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            _ = DebounceRefreshAsync(_searchCts.Token);
        }

        private async Task DebounceRefreshAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(SearchDebounceMilliseconds, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            RefreshFiltered();
        }

        private void RefreshFiltered()
        {
            IEnumerable<VersionActivityItemViewModel> query = _orderedItems;

            query = SelectedCategory switch
            {
                VersionActivityCategory.Favorites => query.Where(i => i.IsFavorited),
                VersionActivityCategory.Likes => query.Where(i => i.IsLiked),
                VersionActivityCategory.Current => query.Where(i => i.StageKind == VersionStage.Current),
                VersionActivityCategory.History => query.Where(i => i.StageKind == VersionStage.History),
                _ => query,
            };

            string keyword = (SearchText ?? string.Empty).Trim();
            if (keyword.Length > 0)
            {
                query = query.Where(i =>
                    i.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Version.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Info.Tags.Any(t => t.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            }

            FilteredItems.Clear();
            foreach (var item in query)
                FilteredItems.Add(item);

            ShowNoFavorites = SelectedCategory == VersionActivityCategory.Favorites
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoLikes = SelectedCategory == VersionActivityCategory.Likes
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoSearchResult = keyword.Length > 0 && FilteredItems.Count == 0;
            ShowNoActivities = keyword.Length == 0
                && FilteredItems.Count == 0
                && SelectedCategory is not (VersionActivityCategory.Favorites or VersionActivityCategory.Likes);

            OnPropertyChanged(nameof(ShowNoFavorites));
            OnPropertyChanged(nameof(ShowNoLikes));
            OnPropertyChanged(nameof(ShowNoSearchResult));
            OnPropertyChanged(nameof(ShowNoActivities));
        }

        /// <summary>
        /// 搜索跳转：清空分类与关键词筛选，让指定活动出现在列表里，并返回该活动行。
        /// 活动不存在时返回 null。
        /// </summary>
        public object? ResolveSearchAnchor(string anchorId)
        {
            if (string.IsNullOrEmpty(anchorId) || !_itemsById.TryGetValue(anchorId, out var item))
                return null;

            _searchCts?.Cancel();
            SelectedCategory = VersionActivityCategory.All;
            SearchText = string.Empty;
            RefreshFiltered();
            return FilteredItems.Contains(item) ? item : null;
        }

        /// <summary>快速启动：捕鱼 = 启停切换；其余活动提示走行内展开区。</summary>
        [RelayCommand]
        private void QuickStart(string? activityId)
        {

            if (string.Equals(activityId, "fishing-catch-battle", StringComparison.OrdinalIgnoreCase))
            {
                if (_spearFishRunner.IsRunning)
                {
                    _spearFishRunner.Stop();    // 在跑 → 停
                }
                else
                {
                    _spearFishRunner.Start();   // 没跑 → 启
                }
                return;
            }

            _logService.Log("[版本活动] 该活动暂未接入快速启动，可展开活动行查看设置");
        }

        /// <summary>Transient 生命周期下防事件挂留；Singleton 下调用亦无害。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _catalogService.CatalogChanged -= OnCatalogChanged;
            _stateService.StateChanged -= OnStateChanged;
        }
    }
}
