using System.IO;
using System.Globalization;
using System.Text.Json;

namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 运行时规则常量。来源优先级：p_balatroconst.json 的 Key/Value 覆盖脚本默认值（与 Lua GameConstants 覆盖逻辑一致）。
    /// 只收录参与计分/手牌上限/知情者槽位/回合结算的字段，展示类常量不进入模型。
    /// </summary>
    public sealed class ScarletGameConstants
    {
        public double PokerSuitCount { get; set; } = 4;
        public double PokerNumberCount { get; set; } = 13;
        public double BonusCardChips { get; set; } = 30;
        public double StoneCardChips { get; set; } = 50;
        public double FoilChips { get; set; } = 50;
        public double HolographicMult { get; set; } = 10;
        public double PolychromeMult { get; set; } = 1.5;
        public double NegativeSlot { get; set; } = 1;
        public double GlassCardBreakChance { get; set; } = 25;
        public int HandLimit { get; set; } = 8;
        public int MaxJokerSlots { get; set; } = 5;
        public int InitialHands { get; set; } = 4;
        public int InitialDiscards { get; set; } = 4;
        public double InitialTargetScore { get; set; } = 300;
        public double TargetScoreMultiplier { get; set; } = 1.5;
    }

    /// <summary>牌型配置行（c_balatrohandstable），GrowthScore/GrowthRate 为每级成长值。</summary>
    public sealed class ScarletHandConfig
    {
        public HandType Type { get; init; }
        public int MinCardNum { get; init; }
        public double Score { get; init; }
        public double GrowthScore { get; init; }
        public double Rate { get; init; }
        public double GrowthRate { get; init; }

        /// <summary>指定等级下的基础筹码与基础倍率（与 ScoreCalculator BaseScore 一致）。</summary>
        public (double Chips, double Mult) GetBase(int level)
        {
            int steps = Math.Max(0, level - 1);
            return (Score + GrowthScore * steps, Rate + GrowthRate * steps);
        }
    }

    /// <summary>知情者（小丑牌）配置行（p_balatrojokerstable），Params 已按 JokerBase 规则解析成数值序列。</summary>
    public sealed class ScarletJokerConfigRow
    {
        public int Id { get; init; }
        public int Type { get; init; }
        public int Quality { get; init; }
        public IReadOnlyList<double> Params { get; init; } = Array.Empty<double>();
    }

    /// <summary>关卡回合配置（p_balatropvefieldtable），用于按 FieldID + RoundIndex 查目标分与牌组。</summary>
    public sealed class ScarletPveFieldConfig
    {
        public int FieldId { get; init; }
        public int RoundIndex { get; init; }
        public double GoalPoint { get; init; }
        public int DeckId { get; init; }
    }

    /// <summary>
    /// 规则配置聚合（只读快照）。所有计分、识别、策略都从这里取值，不写死 8/5 等常量。
    /// </summary>
    public sealed class ScarletGambitConfig
    {
        public const string RuleVersion = "scarlet-gambit-2026.12.18";

        public ScarletGameConstants GameConstants { get; init; } = new();

        public IReadOnlyDictionary<HandType, ScarletHandConfig> Hands { get; init; }
            = new Dictionary<HandType, ScarletHandConfig>();

        public IReadOnlyDictionary<PokerBuffType, double[]> Buffs { get; init; }
            = new Dictionary<PokerBuffType, double[]>();

        public IReadOnlyList<ScarletJokerConfigRow> JokerRows { get; init; } = Array.Empty<ScarletJokerConfigRow>();

        public IReadOnlyDictionary<(int FieldId, int RoundIndex), ScarletPveFieldConfig> PveFields { get; init; }
            = new Dictionary<(int, int), ScarletPveFieldConfig>();

        /// <summary>配置目录内 16 份 JSON 的内容指纹，用于决策日志标注规则版本。</summary>
        public string ConfigFingerprint { get; init; } = string.Empty;

        public double[]? GetBuffParam(PokerBuffType buff)
            => Buffs.TryGetValue(buff, out var p) ? p : null;

        public ScarletHandConfig? GetHandConfig(HandType type)
            => Hands.TryGetValue(type, out var c) ? c : null;

        /// <summary>按知情者 ID 取配置行；找不到时按 Type 回退。</summary>
        public ScarletJokerConfigRow? FindJokerRow(int? jokerId, int jokerType)
        {
            if (jokerId.HasValue)
            {
                foreach (var r in JokerRows)
                    if (r.Id == jokerId.Value) return r;
            }
            foreach (var r in JokerRows)
                if (r.Type == jokerType) return r;
            return null;
        }

        /// <summary>
        /// 按 FieldID + RoundIndex 查目标分；配置表无该回合时回退到该关卡最小回合，再回退到默认目标分。
        /// 实机运行时会与界面读取到的目标分核验，不盲信查表结果。
        /// </summary>
        public ScarletPveFieldConfig? FindPveField(int fieldId, int roundIndex)
        {
            if (PveFields.TryGetValue((fieldId, roundIndex), out var exact)) return exact;

            ScarletPveFieldConfig? firstInField = null;
            foreach (var cfg in PveFields.Values)
            {
                if (cfg.FieldId != fieldId) continue;
                if (firstInField == null || cfg.RoundIndex < firstInField.RoundIndex)
                    firstInField = cfg;
            }
            return firstInField;
        }
    }

    /// <summary>
    /// 16 份原始 JSON 的加载器。只做纯解析，不依赖日志/UI/IO 之外的任何基础设施。
    /// </summary>
    public static class ScarletGambitConfigLoader
    {
        private static readonly string[] RequiredFiles =
        {
            "c_balatroconstconfig.json",
            "c_balatrodecktable.json",
            "c_balatroeditionconstconfig.json",
            "c_balatrohandstable.json",
            "c_balatroplayerdisplaytable.json",
            "c_balatropokerbufftable.json",
            "p_balatrocardpackgetable.json",
            "p_balatroconst.json",
            "p_balatrojokerstable.json",
            "p_balatroplanetstable.json",
            "p_balatroplayertable.json",
            "p_balatropvefieldtable.json",
            "p_balatropveleveltable.json",
            "p_balatroshopdroptable.json",
            "p_balatroshoptable.json",
            "p_balatrotarotstable.json",
        };

        public static ScarletGambitConfig LoadFromDirectory(string directory)
        {
            if (!Directory.Exists(directory))
                throw new DirectoryNotFoundException($"红藤秘弈配置目录不存在: {directory}");

            var constants = new ScarletGameConstants();
            var hands = new Dictionary<HandType, ScarletHandConfig>();
            var buffs = new Dictionary<PokerBuffType, double[]>();
            var jokerRows = new List<ScarletJokerConfigRow>();
            var pveFields = new Dictionary<(int, int), ScarletPveFieldConfig>();

            long fingerprint = 0;

            // 1) p_balatroconst：Key/Value 覆盖默认常量
            using (var doc = LoadRequired(directory, "p_balatroconst.json", ref fingerprint))
            {
                foreach (var row in EnumerateRows(doc.RootElement))
                {
                    string key = GetString(row, "Key");
                    string val = GetString(row, "Value");
                    if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                        continue;

                    switch (key)
                    {
                        case "BonusCardChips": constants.BonusCardChips = d; break;
                        case "StoneCardChips": constants.StoneCardChips = d; break;
                        case "FoilChips": constants.FoilChips = d; break;
                        case "HolographicMult": constants.HolographicMult = d; break;
                        case "PolychromeMult": constants.PolychromeMult = d; break;
                        case "NegativeSlot": constants.NegativeSlot = d; break;
                        case "GlassCardBreakChance": constants.GlassCardBreakChance = d; break;
                        case "HandLimit": constants.HandLimit = (int)d; break;
                        case "MaxJokerSlots": constants.MaxJokerSlots = (int)d; break;
                        case "InitialHands": constants.InitialHands = (int)d; break;
                        case "InitialDiscards": constants.InitialDiscards = (int)d; break;
                    }
                }
            }

            // 2) c_balatrohandstable：牌型基础分/成长/最小张数
            using (var doc = LoadRequired(directory, "c_balatrohandstable.json", ref fingerprint))
            {
                foreach (var row in EnumerateRows(doc.RootElement))
                {
                    int type = GetInt(row, "Type");
                    if (type <= 0) continue;
                    hands[(HandType)type] = new ScarletHandConfig
                    {
                        Type = (HandType)type,
                        MinCardNum = GetInt(row, "MinumCardNum"),
                        Score = GetDouble(row, "Score"),
                        GrowthScore = GetDouble(row, "GrowthScore"),
                        Rate = GetDouble(row, "Rate"),
                        GrowthRate = GetDouble(row, "GrowthRate"),
                    };
                }
            }

            // 3) c_balatropokerbufftable：强化参数（字符串数组，例如幸运牌 "2000=20"）
            using (var doc = LoadRequired(directory, "c_balatropokerbufftable.json", ref fingerprint))
            {
                foreach (var row in EnumerateRows(doc.RootElement))
                {
                    int type = GetInt(row, "Type");
                    if (type <= 0) continue;
                    var arr = new List<double>();
                    if (row.TryGetProperty("Param", out var paramEl) && paramEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in paramEl.EnumerateArray())
                        {
                            string s = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.GetRawText();
                            // 幸运牌保留 "2000=20" 原串会丢信息，这里转成 NaN 占位，真实解析走原始字符串
                            arr.Add(double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN);
                        }
                    }
                    // 幸运牌概率串是 "2000=20" 格式而非纯数字：在 BuffRaw 里保留原串由 Lucky 解析读取
                    buffs[(PokerBuffType)type] = arr.ToArray();
                    if (type == (int)PokerBuffType.LuckyCard)
                    {
                        var raw = new List<double>();
                        if (row.TryGetProperty("Param", out var p2) && p2.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in p2.EnumerateArray())
                            {
                                string s = item.GetString() ?? "";
                                raw.Add(ParseLuckyString(s, "2000=20"));
                                raw.Add(ParseLuckyBonus(s, "20"));
                            }
                        }
                        // 存成 [multChance, multBonus, moneyChance, moneyBonus]
                        buffs[(PokerBuffType)type] = raw.ToArray();
                    }
                }
            }

            // 4) p_balatrojokerstable：Params = Param[] + Param1[]，解析规则与 JokerBase 一致
            using (var doc = LoadRequired(directory, "p_balatrojokerstable.json", ref fingerprint))
            {
                foreach (var row in EnumerateRows(doc.RootElement))
                {
                    var parameters = new List<double>();
                    AppendParams(row, "Param", parameters);
                    AppendParams(row, "Param1", parameters);
                    jokerRows.Add(new ScarletJokerConfigRow
                    {
                        Id = GetInt(row, "ID"),
                        Type = GetInt(row, "Type"),
                        Quality = GetInt(row, "Quality"),
                        Params = parameters,
                    });
                }
            }

            // 5) p_balatropvefieldtable：FieldID + RoundIndex -> GoalPoint / DecKID
            using (var doc = LoadRequired(directory, "p_balatropvefieldtable.json", ref fingerprint))
            {
                foreach (var row in EnumerateRows(doc.RootElement))
                {
                    int fieldId = GetInt(row, "FieldID");
                    int roundIndex = GetInt(row, "RoundIndex");
                    if (fieldId <= 0 || roundIndex <= 0) continue;
                    pveFields[(fieldId, roundIndex)] = new ScarletPveFieldConfig
                    {
                        FieldId = fieldId,
                        RoundIndex = roundIndex,
                        GoalPoint = GetDouble(row, "GoalPoint"),
                        DeckId = GetInt(row, "DecKID"),
                    };
                }
            }

            // 其余 11 份表参与配置完整性校验与指纹（商店/牌组/卡包/行星等当前阶段不直接参与计分）
            foreach (var file in RequiredFiles)
            {
                if (file is "c_balatropokerbufftable.json" or "p_balatroconst.json" or "c_balatrohandstable.json"
                    or "p_balatrojokerstable.json" or "p_balatropvefieldtable.json")
                    continue;
                using var _ = LoadRequired(directory, file, ref fingerprint);
            }

            return new ScarletGambitConfig
            {
                GameConstants = constants,
                Hands = hands,
                Buffs = buffs,
                JokerRows = jokerRows,
                PveFields = pveFields,
                ConfigFingerprint = fingerprint.ToString("x16"),
            };
        }

        private static double ParseLuckyString(string raw, string fallback)
        {
            string s = string.IsNullOrWhiteSpace(raw) ? fallback : raw;
            int eq = s.IndexOf('=');
            string left = eq >= 0 ? s.Substring(0, eq) : s;
            return double.TryParse(left.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 2000;
        }

        private static double ParseLuckyBonus(string raw, string fallback)
        {
            string s = string.IsNullOrWhiteSpace(raw) ? fallback : raw;
            int eq = s.IndexOf('=');
            string right = eq >= 0 ? s.Substring(eq + 1) : fallback;
            return double.TryParse(right.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 20;
        }

        /// <summary>与 JokerBase._parseParamValue 一致：先 tonumber，失败则 A/J/Q/K 映射，其余为 0。</summary>
        private static double ParseParamValue(string raw)
        {
            string s = (raw ?? string.Empty).Trim();
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return v;
            return s.ToUpperInvariant() switch
            {
                "A" => 1,
                "J" => 11,
                "Q" => 12,
                "K" => 13,
                _ => 0,
            };
        }

        private static void AppendParams(JsonElement row, string prop, List<double> target)
        {
            if (!row.TryGetProperty(prop, out var el)) return;
            if (el.ValueKind != JsonValueKind.Array) return;
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number)
                    target.Add(item.GetDouble());
                else if (item.ValueKind == JsonValueKind.String)
                    target.Add(ParseParamValue(item.GetString() ?? string.Empty));
            }
        }

        private static JsonDocument LoadRequired(string directory, string file, ref long fingerprint)
        {
            string path = Path.Combine(directory, file);
            if (!File.Exists(path))
                throw new FileNotFoundException($"红藤秘弈配置表缺失: {path}", path);

            byte[] bytes = File.ReadAllBytes(path);
            // FNV-1a 64 位指纹：只用于日志标注配置版本，不承担安全用途
            unchecked
            {
                const ulong offset = 1469598103934665603UL;
                const ulong prime = 1099511628211UL;
                ulong h = (ulong)fingerprint ^ offset;
                foreach (byte b in bytes)
                {
                    h ^= b;
                    h *= prime;
                }
                fingerprint = (long)h;
            }

            return JsonDocument.Parse(bytes);
        }

        private static IEnumerable<JsonElement> EnumerateRows(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) yield break;
            if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) yield break;
            foreach (var row in rows.EnumerateArray()) yield return row;
        }

        private static string GetString(JsonElement row, string name)
        {
            if (!row.TryGetProperty(name, out var el)) return string.Empty;
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString() ?? string.Empty,
                JsonValueKind.Number => el.GetRawText(),
                _ => string.Empty,
            };
        }

        private static int GetInt(JsonElement row, string name)
        {
            if (!row.TryGetProperty(name, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int i)) return i;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int s)) return s;
            return 0;
        }

        private static double GetDouble(JsonElement row, string name)
        {
            if (!row.TryGetProperty(name, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
            if (el.ValueKind == JsonValueKind.String &&
                double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
            return 0;
        }
    }
}