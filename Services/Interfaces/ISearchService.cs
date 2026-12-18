using System.Collections.Generic;
using TrustSP.Models.Search;

namespace TrustSP.Services.Interfaces
{
    /// <summary>全局功能搜索：汇总各来源的搜索条目并按关键词匹配。</summary>
    public interface ISearchService
    {
        /// <summary>登记一个条目来源（如侧栏菜单树）。来源在每次重建索引时被调用。</summary>
        void RegisterSource(Func<IEnumerable<SearchEntry>> source);

        /// <summary>
        /// 按关键词搜索。多个词用空白分隔，每个词都要命中名称、位置或关键词之一。
        /// 返回 (最多 maxResults 条结果, 命中总数)。
        /// </summary>
        (IReadOnlyList<SearchEntry> Items, int Total) Search(string query, int maxResults = 20);

        /// <summary>按条目编号查找（用于还原搜索历史）。找不到（如活动已下架）时返回 null。</summary>
        SearchEntry? FindById(string id);
    }
}
