using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>manifest.json：订单栏模板名 → 物品ID 映射 + 匹配规则。</summary>
    public class TemplateManifest
    {
        [JsonPropertyName("orderBarTemplates")] public Dictionary<string, string> OrderBarTemplates { get; set; } = new();
        [JsonPropertyName("matchRule")] public string MatchRule { get; set; } = "";
        [JsonPropertyName("exceptions")] public Dictionary<string, string> Exceptions { get; set; } = new();
        [JsonPropertyName("bgColor")] public int[] BgColor { get; set; } = new int[3];

        /// <summary>模板键 → int 物品ID（失败返回 0=无）。</summary>
        public int ToId(string templateKey)
        {
            if (string.IsNullOrEmpty(templateKey)) return 0;
            if (!OrderBarTemplates.TryGetValue(templateKey, out var s)) return 0;
            return int.TryParse(s, out var id) ? id : 0;
        }
    }
}
