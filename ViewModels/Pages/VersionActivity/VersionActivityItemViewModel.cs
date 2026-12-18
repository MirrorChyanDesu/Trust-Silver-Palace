using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models.VersionActivity;
using TrustSP.Services.Interfaces;
using TrustSP.Services.SpearFish;

namespace TrustSP.ViewModels.Pages.VersionActivity
{
    /// <summary>
    /// 单个活动展示项 VM —— 命令源的物理承载：每个活动一个唯一实例，列表行与详情页共用。
    /// 状态以 IVersionActivityStateService 为单一事实源。
    /// 批 4：鱼获大作战接 SpearFishRunner（Singleton），启动按钮启用；其余活动维持禁用。
    /// </summary>
    public partial class VersionActivityItemViewModel : ObservableObject
    {
        private readonly IVersionActivityStateService _stateService;
        private readonly ILogService _logService;

        /// <summary>有执行器的活动（鱼获大作战）持有此实例；其余为 null → 启动按钮禁用。</summary>
        private readonly SpearFishRunner? _runner;

        public VersionActivityItemViewModel(
            VersionActivityInfo info,
            bool isDetailEnabled,
            IVersionActivityStateService stateService,
            ILogService logService,
            SpearFishRunner? runner)
        {
            Info = info;
            IsDetailEnabled = isDetailEnabled;
            _stateService = stateService;
            _logService = logService;

            // —— 批 4 接线：仅鱼获大作战绑定 Runner。Runner 由页面 VM 注入，
            //    不再从全局容器里取：依赖写在构造函数签名里，无容器环境也能构造本类 ——
            if (IsFishingActivity(info))
            {
                _runner = runner;
                if (_runner != null)
                    _runner.PropertyChanged += OnRunnerPropertyChanged;
            }

            _stateService.StateChanged += OnStateChanged;
            SyncFromState();
        }

        private static bool IsFishingActivity(VersionActivityInfo info) =>
            (info.Id?.Contains("fish", StringComparison.OrdinalIgnoreCase) ?? false)
            || (info.Title?.Contains("鱼获") ?? false);

        public VersionActivityInfo Info { get; }
        public string Id => Info.Id;
        public string Title => Info.Title;
        public string Version => Info.Version;
        public string Description => Info.Description;
        public VersionStage StageKind => Info.StageKind;

        public bool IsCurrent => Info.StageKind == VersionStage.Current;
        public bool IsDetailEnabled { get; }

        // —— 行内展开（替代旧详情页）：展开后在本行卡片下方显示设置内容，其余行自然下移 ——
        /// <summary>本行是否可展开（有设置内容才展开；无内容时点击箭头自动回弹）。</summary>
        public bool HasSettings => SettingsContent != null;

        public object? SettingsContent { get; private set; }

        /// <summary>由总页面 VM 在重建条目时注入行内设置视图（自带 DataContext）。</summary>
        public void SetSettingsContent(object? content)
        {
            SettingsContent = content;
            OnPropertyChanged(nameof(SettingsContent));
            OnPropertyChanged(nameof(HasSettings));
        }

        [ObservableProperty]
        private bool _isExpanded;

        partial void OnIsExpandedChanged(bool value)
        {
            // 没有可展开的内容时保持收起，避免出现空壳展开区
            if (value && SettingsContent is null)
                IsExpanded = false;
        }

        // —— 启动按钮：接 Runner 的状态与命令 ——
        public bool CanToggle => _runner != null;

        [ObservableProperty]
        private bool _isRunningForUi;

        public string ToggleText => IsRunningForUi ? "停止" : "启动";

        partial void OnIsRunningForUiChanged(bool value) => OnPropertyChanged(nameof(ToggleText));

        private void OnRunnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null || e.PropertyName == nameof(SpearFishRunner.IsRunning))
                IsRunningForUi = _runner!.IsRunning;
        }

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void Toggle()
        {
            if (_runner == null) return;
            if (_runner.IsRunning) _runner.Stop();
            else _runner.Start();
        }

        [ObservableProperty]
        private bool _isFavorited;

        [ObservableProperty]
        private bool _isLiked;

        public bool ShowFavoriteHollow => !IsFavorited;
        public bool ShowFavoriteFilled => IsFavorited;
        public bool ShowLikeHollow => !IsLiked;
        public bool ShowLikeFilled => IsLiked;

        partial void OnIsFavoritedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowFavoriteHollow));
            OnPropertyChanged(nameof(ShowFavoriteFilled));
        }

        partial void OnIsLikedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowLikeHollow));
            OnPropertyChanged(nameof(ShowLikeFilled));
        }

        [RelayCommand]
        private void ToggleFavorite()
        {
            bool now = _stateService.ToggleFavorite(Id);
            _logService.Log($"[版本活动] {(now ? "收藏" : "取消收藏")}：{Title}（{Id}）");
            IsFavorited = now;
        }

        [RelayCommand]
        private void ToggleLike()
        {
            bool now = _stateService.ToggleLike(Id);
            _logService.Log($"[版本活动] {(now ? "喜欢" : "取消喜欢")}：{Title}（{Id}）");
            IsLiked = now;
        }

        private void SyncFromState()
        {
            IsFavorited = _stateService.IsFavorite(Id);
            IsLiked = _stateService.IsLiked(Id);
        }

        private void OnStateChanged(object? sender, EventArgs e) => SyncFromState();

        /// <summary>总页面 VM 重建条目集合时解绑事件，防止旧实例挂留。</summary>
        public void Detach()
        {
            _stateService.StateChanged -= OnStateChanged;
            if (_runner != null)
                _runner.PropertyChanged -= OnRunnerPropertyChanged;
        }
    }
}
