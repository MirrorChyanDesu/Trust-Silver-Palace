using System.IO;
using System.Text.Json;

namespace TrustSP.Services.Dps.LocalV2
{
    /// <summary>
    /// effectIndex → 技能中文名查找表。数据来自 nte-dps-toolkit 的 skill_attribution_catalog.json，
    /// 由 Assets/Nte_Dps/skill_effects.json 提供。游戏版本更新后单独更新该 JSON 即可，不改代码。
    /// </summary>
    internal sealed class DpsSkillTable
    {
        private const string RelPath = "Assets/Nte_Dps/skill_effects.json";
        private static Dictionary<uint, SkillEntry>? _table;
        private static readonly object _lock = new();

        internal sealed record SkillEntry(string? Name, string Key, uint[] Owners);

        public static string? GetName(uint effectIndex)
        {
            var t = GetTable();
            if (t is not null && t.TryGetValue(effectIndex, out var e) && !string.IsNullOrEmpty(e.Name))
                return e.Name;
            return null;
        }

        /// <summary>
        /// 无中文名时回退到内部键名，并剥掉常见前后缀（GE_ / _BP / _Damage），
        /// 例如 GE_boss_26_act09_Dmg03_BP → boss_26_act09_Dmg03，至少能认出是哪个技能。
        /// </summary>
        public static string GetDisplayName(uint effectIndex)
        {
            var name = GetName(effectIndex);
            if (!string.IsNullOrEmpty(name)) return name;
            var t = GetTable();
            if (t is not null && t.TryGetValue(effectIndex, out var e))
            {
                var key = e.Key;
                if (string.IsNullOrEmpty(key)) return $"技能 {effectIndex}";
                if (key.StartsWith("GE_", StringComparison.OrdinalIgnoreCase)) key = key[3..];
                if (key.EndsWith("_BP", StringComparison.OrdinalIgnoreCase)) key = key[..^3];
                if (key.EndsWith("_Damage", StringComparison.OrdinalIgnoreCase)) key = key[..^7];
                return string.IsNullOrEmpty(key) ? $"技能 {effectIndex}" : key;
            }
            return $"技能 {effectIndex}";
        }

        private static Dictionary<uint, SkillEntry>? GetTable()
        {
            lock (_lock)
            {
                if (_table is not null) return _table;
                _table = TryLoad();
                return _table;
            }
        }

        private static Dictionary<uint, SkillEntry>? TryLoad()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, RelPath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("effects", out var effects)) return null;
                var table = new Dictionary<uint, SkillEntry>();
                foreach (var prop in effects.EnumerateObject())
                {
                    if (!uint.TryParse(prop.Name, out var idx)) continue;
                    var name = prop.Value.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() : null;
                    var key = prop.Value.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String
                        ? k.GetString() ?? "" : "";
                    var owners = new List<uint>();
                    if (prop.Value.TryGetProperty("owners", out var o) && o.ValueKind == JsonValueKind.Array)
                        foreach (var item in o.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out var cid)) owners.Add(cid);
                    table[idx] = new SkillEntry(name, key, owners.ToArray());
                }
                return table.Count == 0 ? null : table;
            }
            catch { return null; }
        }
    }
}
