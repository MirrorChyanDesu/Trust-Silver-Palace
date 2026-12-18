using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Messaging;
using TrustSP.Helpers;
using TrustSP.Models.Search;
using TrustSP.Models.VersionActivity;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages;
using TrustSP.Views.Pages;

namespace TrustSP.Services.Implementations
{
    /// <summary>
    /// 全局功能搜索实现。条目来源有三类：
    ///   1. 登记清单 SearchCatalog（页面内的功能点）
    ///   2. 工具箱（IToolkitService）与版本活动（IVersionActivityCatalogService）——自动收集
    ///   3. 通过 RegisterSource 登记的动态来源（侧栏菜单树）——自动收集
    /// 索引带缓存，切换语言或活动目录变化时失效并在下次搜索时重建。
    /// </summary>
    public sealed class SearchService : ISearchService, IRecipient<LanguageChangedMessage>
    {
        private const string LocationSeparator = " › ";

        private readonly IToolkitService _toolkit;
        private readonly IVersionActivityCatalogService _activities;
        private readonly List<Func<IEnumerable<SearchEntry>>> _sources = new();
        private List<SearchEntry>? _cache;

        public SearchService(IToolkitService toolkit, IVersionActivityCatalogService activities)
        {
            _toolkit = toolkit;
            _activities = activities;
            _activities.CatalogChanged += (_, _) => _cache = null;
            WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this);
        }

        public void Receive(LanguageChangedMessage message) => _cache = null;

        public void RegisterSource(Func<IEnumerable<SearchEntry>> source)
        {
            if (source == null) return;
            _sources.Add(source);
            _cache = null;
        }

        public (IReadOnlyList<SearchEntry> Items, int Total) Search(string query, int maxResults = 20)
        {
            var terms = (query ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.ToLowerInvariant())
                .ToArray();
            if (terms.Length == 0)
                return (Array.Empty<SearchEntry>(), 0);

            var all = Build();
            var hits = new List<(int Score, int Order, SearchEntry Entry)>();
            for (var i = 0; i < all.Count; i++)
            {
                var score = Score(all[i], terms);
                if (score >= 0)
                    hits.Add((score, i, all[i]));
            }

            var ordered = hits.OrderBy(h => h.Score).ThenBy(h => h.Order).Select(h => h.Entry).ToList();
            return (ordered.Take(Math.Max(0, maxResults)).ToList(), ordered.Count);
        }

        public SearchEntry? FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var all = Build();
            return all.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        }

        private List<SearchEntry> Build()
        {
            if (_cache != null) return _cache;

            var list = new List<SearchEntry>();
            list.AddRange(SearchCatalog.Entries);
            list.AddRange(ToolkitEntries());
            list.AddRange(ActivityEntries());
            foreach (var source in _sources)
                list.AddRange(source() ?? Enumerable.Empty<SearchEntry>());

            _cache = list;
            return list;
        }

        private IEnumerable<SearchEntry> ToolkitEntries()
        {
            foreach (var tool in _toolkit.GetTools())
            {
                yield return new SearchEntry
                {
                    Id = "tool:" + tool.Key,
                    Name = tool.DisplayName,
                    Location = "工具箱",
                    Keywords = KeywordsFor("tool:" + tool.Key),
                    IconName = tool.IconName,
                    IsEnabled = tool.IsEnabled,
                    Activate = () => _toolkit.Activate(tool),
                };
            }
        }

        private IEnumerable<SearchEntry> ActivityEntries()
        {
            foreach (var info in _activities.Activities)
            {
                var keywords = new List<string> { info.Description, info.Version };
                keywords.AddRange(info.Tags);
                yield return new SearchEntry
                {
                    Id = "activity:" + info.Id,
                    Name = info.Title,
                    NameResolved = true,
                    Location = "版本活动",
                    Keywords = keywords.Where(k => !string.IsNullOrWhiteSpace(k)).ToArray(),
                    PageType = typeof(VersionActivityPage),
                    AnchorId = info.Id,
                    IconName = "Rocket24",
                    IsEnabled = info.Enabled,
                };
            }
        }

        private static string[] KeywordsFor(string id) =>
            SearchCatalog.DynamicKeywords.TryGetValue(id, out var extra) ? extra : Array.Empty<string>();

        /// <summary>
        /// 返回 -1 表示未命中；否则为排序分，越小越靠前：
        /// 名称开头命中 0 分，名称中间命中 1 分，只在位置或关键词里命中 2 分，按每个词累加。
        /// </summary>
        private static int Score(SearchEntry entry, string[] terms)
        {
            var names = new List<string>();
            var others = new List<string>();
            if (!string.IsNullOrEmpty(entry.Name))
            {
                names.Add(entry.Name);
                if (!entry.NameResolved)
                {
                    var localized = TranslationService.Instance[entry.Name];
                    if (!string.Equals(localized, entry.Name, StringComparison.Ordinal))
                        names.Add(localized);
                }
            }
            foreach (var segment in (entry.Location ?? string.Empty).Split(LocationSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                others.Add(segment);
                var localized = TranslationService.Instance[segment];
                if (!string.Equals(localized, segment, StringComparison.Ordinal))
                    others.Add(localized);
            }
            others.AddRange(entry.Keywords);

            var score = 0;
            foreach (var term in terms)
            {
                if (names.Any(n => n.StartsWith(term, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (names.Any(n => n.Contains(term, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 1;
                    continue;
                }
                if (others.Any(o => o.Contains(term, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 2;
                    continue;
                }
                return -1;
            }
            return score;
        }
    }
}
