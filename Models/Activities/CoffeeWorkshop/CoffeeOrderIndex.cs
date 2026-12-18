using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>coffee_order_index.json：101 组合真值表 + ID名称映射 + 模板键映射。</summary>
    public class CoffeeOrderIndex
    {
        /// <summary>"[豆,杯,[配料...]]" → 订单ID列表。key 形如 "[0, 0, []]"。</summary>
        [JsonPropertyName("compositions")] public Dictionary<string, int[]> Compositions { get; set; } = new();

        [JsonPropertyName("normalized_typos")] public List<string[]> NormalizedTypos { get; set; } = new();
        [JsonPropertyName("stats")] public OrderIndexStats Stats { get; set; } = new();
        [JsonPropertyName("id_name_map")] public IdNameMap IdNameMap { get; set; } = new();
        [JsonPropertyName("template_keys")] public Dictionary<string, string> TemplateKeys { get; set; } = new();
        [JsonPropertyName("finish_cup_rule")] public FinishCupRule FinishCupRule { get; set; } = new();

        /// <summary>按需求向量生成真值表 key（与 json 中的字面格式一致）。</summary>
        public static string BuildKey(int beanId, int cupId, IReadOnlyList<int> addins)
        {
            var addinsText = addins.Count == 0 ? "" : string.Join(", ", addins);
            return $"[{beanId}, {cupId}, [{addinsText}]]";
        }

        /// <summary>组合是否在 101 真值表内（合法订单）。</summary>
        public bool IsLegal(CoffeeOrderDemand demand)
        {
            if (demand == null) return false;
            return Compositions.ContainsKey(BuildKey(demand.BeanId, demand.CupId, demand.AddInsIds));
        }

        public string Describe(CoffeeOrderDemand demand)
        {
            if (demand == null) return "(空)";
            string bean = NameOf("bean", demand.BeanId);
            string cup = NameOf("cup", demand.CupId);
            string addins = string.Join(" + ", demand.AddInsIds.ConvertAll(i => NameOf("addins", i)));
            return $"{bean} / {cup} / [{addins}]";
        }

        private static readonly System.Text.RegularExpressions.Regex KeyRegex =
            new(@"^\[\s*(\d+)\s*,\s*(\d+)\s*,\s*\[(.*?)\]\s*\]$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>把 "[33620005, 3, [33630004]]" 拆成 (bean, cup, addins)。</summary>
        public static bool TryParseKey(string key, out int bean, out int cup, out List<int> addins)
        {
            bean = cup = 0; addins = new List<int>();
            if (string.IsNullOrEmpty(key)) return false;
            var m = KeyRegex.Match(key);
            if (!m.Success) return false;
            bean = int.Parse(m.Groups[1].Value);
            cup = int.Parse(m.Groups[2].Value);
            string inner = m.Groups[3].Value.Trim();
            if (inner.Length > 0)
                foreach (var part in inner.Split(','))
                    if (int.TryParse(part.Trim(), out int v)) addins.Add(v);
            return true;
        }

        /// <summary>
        /// 真值表约束修正：豆/杯可信、配料瓶型相近（香草/榛果/焦糖几乎同形）时，按 101 组合筛出
        /// 与已认豆杯一致、配料个数一致、且每个配料都有可信分数的合法组合，取平均分最高的那条。
        /// 游戏不会刷不存在的组合，所以"读出来不合法"基本等于"配料读错"，用真值表倒推比直接报错停更合理。
        /// </summary>
        public bool TryRepairAddins(int beanId, int cupId, int addinCount,
                                   IReadOnlyDictionary<int, double> addinScores, double minAddinScore,
                                   out List<int> addins, out double bestAvg)
        {
            addins = new List<int>();
            bestAvg = 0;
            if (addinScores == null || addinScores.Count == 0) return false;

            bool found = false;
            foreach (var kv in Compositions)
            {
                if (!TryParseKey(kv.Key, out int b, out int c, out var list)) continue;
                if (b != beanId || c != cupId) continue;
                if (list.Count != addinCount || list.Count == 0) continue;

                double sum = 0;
                bool ok = true;
                foreach (int id in list)
                {
                    if (!addinScores.TryGetValue(id, out double s) || s < minAddinScore) { ok = false; break; }
                    sum += s;
                }
                if (!ok) continue;

                double avg = sum / list.Count;
                if (!found || avg > bestAvg)
                {
                    bestAvg = avg;
                    addins = new List<int>(list);
                    found = true;
                }
            }
            return found;
        }

        private string NameOf(string group, int id)
        {
            var map = group switch
            {
                "bean" => IdNameMap.Bean,
                "cup" => IdNameMap.Cup,
                "addins" => IdNameMap.Addins,
                _ => null
            };
            return map != null && map.TryGetValue(id.ToString(), out var n) ? n : id.ToString();
        }
    }

    public class OrderIndexStats
    {
        [JsonPropertyName("total_orders")] public int TotalOrders { get; set; }
        [JsonPropertyName("unique_compositions")] public int UniqueCompositions { get; set; }
        [JsonPropertyName("ingre_ids")] public int[] IngreIds { get; set; } = System.Array.Empty<int>();
        [JsonPropertyName("addins_ids")] public int[] AddinsIds { get; set; } = System.Array.Empty<int>();
        [JsonPropertyName("cup_values")] public int[] CupValues { get; set; } = System.Array.Empty<int>();
    }

    public class IdNameMap
    {
        [JsonPropertyName("bean")] public Dictionary<string, string> Bean { get; set; } = new();
        [JsonPropertyName("cup")] public Dictionary<string, string> Cup { get; set; } = new();
        [JsonPropertyName("addins")] public Dictionary<string, string> Addins { get; set; } = new();
        [JsonPropertyName("froth_rule")] public string FrothRule { get; set; } = "";
        [JsonPropertyName("mutex_group")] public string MutexGroup { get; set; } = "";
    }

    public class FinishCupRule
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("statistical_rule")] public string StatisticalRule { get; set; } = "";
        [JsonPropertyName("exception")] public string Exception { get; set; } = "";
    }
}
