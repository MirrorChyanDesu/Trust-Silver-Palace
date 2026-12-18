using System;

namespace TrustSP.Models.Search
{
    /// <summary>
    /// 搜索条目（纯数据，零 UI 依赖）。
    /// Name / Location 是翻译 key（中文原文）；NameResolved=true 表示 Name 已是当前语言的成品文本，不再翻译。
    /// </summary>
    public sealed class SearchEntry
    {
        /// <summary>唯一编号（清单条目用 "组.名称"，动态条目用 "前缀:键"）。</summary>
        public string Id { get; init; } = "";

        public string Name { get; init; } = "";

        /// <summary>名称已是成品文本（如侧栏菜单、活动标题），不再经过翻译。</summary>
        public bool NameResolved { get; init; }

        /// <summary>所在位置，多级用 " › " 分隔，每一级都是翻译 key。</summary>
        public string Location { get; init; } = "";

        /// <summary>关键词（原文匹配，不翻译）。</summary>
        public string[] Keywords { get; init; } = Array.Empty<string>();

        /// <summary>要跳转到的页面类型；为空且 Activate 非空时表示直接执行的动作（如打开工具窗口）。</summary>
        public Type? PageType { get; init; }

        /// <summary>页面内的定位标记编号；为空表示只跳到页面。</summary>
        public string? AnchorId { get; init; }

        /// <summary>SymbolRegular 枚举名，解析失败时回落 Search24。</summary>
        public string IconName { get; init; } = "Search24";

        public bool IsEnabled { get; init; } = true;

        public Action? Activate { get; init; }
    }

    /// <summary>
    /// 页面 VM 可选实现：把搜索定位标记解析成页面上能看到的对象。
    /// 返回 FrameworkElement 表示直接定位到它；返回其他对象表示它是页面上某个列表里的一项，由定位器找它的容器。
    /// </summary>
    public interface ISearchJumpTarget
    {
        object? ResolveSearchAnchor(string anchorId);
    }
}
