using System;
using System.Collections.Generic;
using System.IO;

namespace TrustSP.Helpers.Utils
{
    /// <summary>
    /// DPS 六属性图标目录：中文属性名 → Assets\Nte_Dps\Attributes_Ico\*.png 绝对路径。
    /// 映射（游戏内部代号）：光=Cosmos / 暗=Chaos / 魂=Psyche / 相=Lakshana / 灵=Anima / 咒=Incantation。
    /// 数据来源随程序打包的静态图片，由 csproj 的 Assets\**\*.* Content 规则拷贝到输出目录。
    /// 查不到返回 null，调用方回落为文字属性标记。
    /// </summary>
    public static class DpsAttributeIconCatalog
    {
        private static readonly Dictionary<string, string> IconByAttribute = new(StringComparer.Ordinal)
        {
            ["光"] = "Cosmos.png",
            ["暗"] = "Chaos.png",
            ["魂"] = "Psyche.png",
            ["相"] = "Lakshana.png",
            ["灵"] = "Anima.png",
            ["咒"] = "Incantation.png",
        };

        /// <summary>按中文属性名解析图标绝对路径；属性名为空 / 未映射 / 文件缺失时返回 null。</summary>
        public static string? Resolve(string? attribute)
        {
            if (string.IsNullOrWhiteSpace(attribute)) return null;
            if (!IconByAttribute.TryGetValue(attribute.Trim(), out var file)) return null;
            var path = Path.Combine(AppContext.BaseDirectory,
                "Assets", "Nte_Dps", "Attributes_Ico", file);
            return File.Exists(path) ? path : null;
        }

        /// <summary>按角色 ID 解析属性图标（先查属性名，再查图标）。</summary>
        public static string? ResolveById(uint charId)
            => Resolve(TrustSP.Services.Dps.DpsCharacterTable.GetAttribute(charId));
    }
}
