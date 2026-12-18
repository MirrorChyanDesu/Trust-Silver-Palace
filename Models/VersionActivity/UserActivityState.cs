using System.Collections.Generic;

namespace TrustSP.Models.VersionActivity
{
    /// <summary>
    /// 用户状态文件（UserData/VersionActivityState.json）的形状。
    /// 与活动目录完全分离：目录描述"有什么活动"，本文件描述"用户做了什么"，靠 Id 关联。
    /// 落盘序列化统一走 CamelCase（favorites/likes），读取大小写不敏感。
    /// </summary>
    public class UserActivityState
    {
        /// <summary>收藏的活动 Id 列表。可能含已失效 Id（活动下架），展示层与目录求交后忽略。</summary>
        public List<string> Favorites { get; set; } = new();

        /// <summary>喜欢的活动 Id 列表。同上。</summary>
        public List<string> Likes { get; set; } = new();
    }
}
