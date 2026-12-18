using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Helpers;
using TrustSP.Models.Search;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>搜索页 VM：输入关键词 → 调用搜索服务 → 输出带编号的结果列表；点击结果后把条目交给视图层跳转。</summary>
    public partial class SearchPageViewModel : ObservableObject
    {
        /// <summary>最多显示的结果条数。</summary>
        public const int MaxResults = 20;

        /// <summary>最多保留的搜索历史条数。</summary>
        public const int MaxHistory = 20;

        private const string LocationSeparator = " › ";

        private readonly ISearchService _searchService;
        private readonly IConfigService _configService;

        public SearchPageViewModel(ISearchService searchService, IConfigService configService)
        {
            _searchService = searchService;
            _configService = configService;
            RefreshHistory();
        }

        /// <summary>用户点击了某条结果，请求跳转到对应位置（由页面订阅并执行）。</summary>
        public event Action<SearchEntry>? JumpRequested;

        public ObservableCollection<SearchResultItem> Results { get; } = new();

        /// <summary>最近打开过的功能，最新的排在最前；点击可直接跳转。</summary>
        public ObservableCollection<SearchResultItem> History { get; } = new();

        /// <summary>还没有输入任何内容时显示的引导文字。</summary>
        public bool IsEmptyHintVisible => string.IsNullOrWhiteSpace(SearchText);

        /// <summary>有输入但一条都没搜到。</summary>
        [ObservableProperty]
        private bool _hasNoResult;

        /// <summary>命中数超过上限，列表只显示了前一部分。</summary>
        [ObservableProperty]
        private bool _resultTruncated;

        /// <summary>有输入且至少搜到一条。</summary>
        [ObservableProperty]
        private bool _hasResult;

        /// <summary>结果数量提示，如「找到 12 条相关功能」。</summary>
        [ObservableProperty]
        private string _resultSummary = string.Empty;

        /// <summary>搜索历史区是否显示（只在搜索框为空且有历史时显示）。</summary>
        [ObservableProperty]
        private bool _isHistoryVisible;

        [ObservableProperty]
        private string _searchText = string.Empty;

        partial void OnSearchTextChanged(string value)
        {
            OnPropertyChanged(nameof(IsEmptyHintVisible));
            IsHistoryVisible = IsEmptyHintVisible && History.Count > 0;
            RunSearch();
        }

        [RelayCommand]
        private void Search() => RunSearch();

        [RelayCommand]
        private void OpenResult(SearchResultItem? item)
        {
            if (item == null || !item.Entry.IsEnabled) return;
            AddToHistory(item.Entry.Id);
            JumpRequested?.Invoke(item.Entry);
        }

        [RelayCommand]
        private void OpenHistory(SearchResultItem? item)
        {
            if (item == null || !item.Entry.IsEnabled) return;
            AddToHistory(item.Entry.Id);
            JumpRequested?.Invoke(item.Entry);
        }

        [RelayCommand]
        private void ClearHistory()
        {
            _configService.Update(config =>
            {
                if (config.SearchHistory == null) config.SearchHistory = new List<string>();
                else config.SearchHistory.Clear();
            });
            RefreshHistory();
        }

        /// <summary>把配置里保存的历史编号换成当前语言的条目；已不存在的条目（如活动下架）不再显示。</summary>
        public void RefreshHistory()
        {
            History.Clear();
            var ids = _configService.Load().SearchHistory;
            if (ids != null)
            {
                foreach (var id in ids)
                {
                    var entry = _searchService.FindById(id);
                    if (entry != null)
                        History.Add(new SearchResultItem(History.Count + 1, entry, Array.Empty<string>()));
                }
            }
            IsHistoryVisible = IsEmptyHintVisible && History.Count > 0;
        }

        private void AddToHistory(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _configService.Update(config =>
            {
                if (config.SearchHistory == null) config.SearchHistory = new List<string>();
                var list = config.SearchHistory;
                list.Remove(id);
                list.Insert(0, id);
                while (list.Count > MaxHistory)
                    list.RemoveAt(list.Count - 1);
            });
            RefreshHistory();
        }

        private void RunSearch()
        {
            var query = SearchText?.Trim() ?? string.Empty;
            Results.Clear();
            HasNoResult = false;
            HasResult = false;
            ResultTruncated = false;
            ResultSummary = string.Empty;
            if (query.Length == 0) return;

            var (items, total) = _searchService.Search(query, MaxResults);
            var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var number = 1;
            foreach (var entry in items)
                Results.Add(new SearchResultItem(number++, entry, terms));

            HasNoResult = total == 0;
            HasResult = total > 0;
            ResultTruncated = total > items.Count;
            if (total > 0)
                ResultSummary = string.Format(TranslationService.Instance["找到 {0} 条相关功能"], total);
        }

        internal static string LocalizeLocation(string location)
        {
            if (string.IsNullOrEmpty(location)) return string.Empty;
            var parts = location
                .Split(LocationSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(segment => TranslationService.Instance[segment]);
            return string.Join(LocationSeparator, parts);
        }
    }

    /// <summary>搜索结果的一行。</summary>
    public sealed class SearchResultItem
    {
        public SearchResultItem(int number, SearchEntry entry, string[] terms)
        {
            Number = number;
            Entry = entry;
            Name = entry.NameResolved ? entry.Name : TranslationService.Instance[entry.Name];
            Location = SearchPageViewModel.LocalizeLocation(entry.Location);
            NameParts = BuildParts(Name, terms);
        }

        public int Number { get; }

        public SearchEntry Entry { get; }

        public string Name { get; }

        /// <summary>所在位置（如「设置 › 其他设置」），页面级条目为空。</summary>
        public string Location { get; }

        /// <summary>尚未开放，可搜到但点击不跳转。</summary>
        public bool IsDisabled => !Entry.IsEnabled;

        public bool HasLocation => !string.IsNullOrEmpty(Location);

        /// <summary>显示用的序号，如「1.」。</summary>
        public string NumberText => Number + ".";

        public bool IsEnabled => Entry.IsEnabled;

        /// <summary>名称按命中的词拆成的片段，命中的部分加粗显示。</summary>
        public IReadOnlyList<SearchTextPart> NameParts { get; }

        private static IReadOnlyList<SearchTextPart> BuildParts(string name, string[] terms)
        {
            var hit = new bool[name.Length];
            foreach (var term in terms)
            {
                if (term.Length == 0 || term.Length > name.Length) continue;
                var index = 0;
                while (index <= name.Length - term.Length)
                {
                    var found = name.IndexOf(term, index, term.Length, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    for (var i = found; i < found + term.Length; i++)
                        hit[i] = true;
                    index = found + term.Length;
                }
            }

            var parts = new List<SearchTextPart>();
            var start = 0;
            while (start < name.Length)
            {
                var isMatch = hit[start];
                var end = start + 1;
                while (end < name.Length && hit[end] == isMatch)
                    end++;
                parts.Add(new SearchTextPart(name.Substring(start, end - start), isMatch));
                start = end;
            }
            return parts;
        }
    }

    public readonly record struct SearchTextPart(string Text, bool IsMatch);
}
