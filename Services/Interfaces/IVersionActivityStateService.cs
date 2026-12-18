using System;
using System.Collections.Generic;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Interfaces
{
    /// <summary>
    /// 版本活动用户状态服务：收藏/喜欢的唯一持久化出口（UserData/VersionActivityState.json）。
    /// 写入走"临时文件 + 替换"；文件损坏自动备份 .bad 后重建默认，绝不因状态文件拖垮 UI。
    /// </summary>
    public interface IVersionActivityStateService
    {
        /// <summary>收藏 Id 集合（含已失效 Id，展示层负责与目录求交）。</summary>
        IReadOnlyCollection<string> Favorites { get; }

        /// <summary>喜欢 Id 集合（同上）。</summary>
        IReadOnlyCollection<string> Likes { get; }

        /// <summary>状态变更事件（Toggle 后触发；跨实例同步的唯一通知源）。</summary>
        event EventHandler? StateChanged;

        bool IsFavorite(string id);
        bool IsLiked(string id);

        /// <summary>切换收藏并立即落盘。返回切换后的状态（true=已收藏）。</summary>
        bool ToggleFavorite(string id);

        /// <summary>切换喜欢并立即落盘。返回切换后的状态（true=已喜欢）。</summary>
        bool ToggleLike(string id);
    }
}
