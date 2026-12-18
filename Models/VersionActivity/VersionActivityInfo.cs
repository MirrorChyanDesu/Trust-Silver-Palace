using System;
using System.Collections.Generic;

namespace TrustSP.Models.VersionActivity
{
    /// <summary>版本归属枚举。分类判断的唯一依据（stage 铁律）。</summary>
    public enum VersionStage
    {
        Current,
        History,
    }

    /// <summary>
    /// 版本活动目录条目（对应 Assets/VersionActivities/activities.json 的 activities 数组元素）。
    /// 只描述活动的"静态事实"。收藏/喜欢状态一律走 UserActivityState，靠 Id 关联，绝不混入本类。
    /// </summary>
    public class VersionActivityInfo
    {
        /// <summary>唯一标识，目录与用户状态之间的关联键。必填，重复/空 Id 的条目拒载。</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>活动名称。必填。</summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>所属版本号，如 "1.5"。仅展示与一致性软校验用，不参与分类。</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>json 中的 stage 原始字符串（"Current"/"History"，不区分大小写）。解析结果写入 StageKind。</summary>
        public string Stage { get; set; } = "History";

        /// <summary>解析后的强类型归属，由目录服务加载时填充。json 中不出现此字段。</summary>
        public VersionStage StageKind { get; set; } = VersionStage.History;

        /// <summary>
        /// 详情子页路由名（对应 Views/Pages/VersionActivity/ 下的活动文件夹名，如 "FishingCatchBattle"）。
        /// 为空或未注册对应 View 时，详情入口禁用（详情区显示占位）。
        /// </summary>
        public string Route { get; set; } = string.Empty;

        /// <summary>一句话简介：列表行展示 / 详情区顶部。</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>标签，展示用。</summary>
        public List<string> Tags { get; set; } = new();

        /// <summary>同版本内的排序权重，小者在前。</summary>
        public int SortOrder { get; set; }

        /// <summary>false 时整条目隐藏（保留在 json 中便于日后复开）。</summary>
        public bool Enabled { get; set; } = true;
    }

    /// <summary>activities.json 根对象。</summary>
    public class VersionActivityCatalog
    {
        /// <summary>
        /// 当前游戏版本号。【仅】用于界面展示和一致性软校验。
        /// 铁律：分类判断一律看 stage，currentVersion 不参与任何分类逻辑。
        /// </summary>
        public string CurrentVersion { get; set; } = string.Empty;

        public List<VersionActivityInfo> Activities { get; set; } = new();
    }
}
