using System;
using System.Collections.Generic;
using TrustSP.Models.VersionActivity;

namespace TrustSP.Services.Interfaces
{
    /// <summary>
    /// 版本活动目录服务：读取 Assets/VersionActivities/ 下的目录 json（开发者模式额外合并测试目录），
    /// 校验、排序后供 UI 消费。目录是只读数据源 —— 收藏/喜欢绝不写回目录。
    /// 加载在服务构造时同步完成（文件极小），失败不抛异常，只记日志留空目录。
    /// </summary>
    public interface IVersionActivityCatalogService
    {
        /// <summary>当前有效条目（已合并、已过滤非法项、已排序：Current 优先 → 版本倒序 → SortOrder → 名称）。</summary>
        IReadOnlyList<VersionActivityInfo> Activities { get; }

        /// <summary>目录变化事件（Reload 完成后触发；构造时的首次加载不触发）。</summary>
        event EventHandler? CatalogChanged;

        /// <summary>按 Id 查找条目；不存在返回 null。匹配不区分大小写（与状态服务一致）。</summary>
        VersionActivityInfo? FindById(string id);

        /// <summary>重新加载目录（开发者改 json 后热刷新用）。</summary>
        void Reload();
    }
}
