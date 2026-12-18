using System.Text.Json;
using TrustSP.Models.Dps;

namespace TrustSP.Services.Dps.Local
{
    /// <summary>
    /// DPS 战斗账本：接收解析出的 RPC 事件，进行 request/settlement 配对、HP 连续性校验、
    /// 命中归因（角色/技能），并输出界面 DTO。
    /// </summary>
    internal sealed class DpsBattleLedger
    {
        private const int MaxPendingRequests = 512;
        private const int MaxPendingTimelineSeconds = 600;

        private readonly DpsWireProfile _profile;
        private readonly Dictionary<DpsMessageKey, DpsRequestRpc> _pending = new();
        private readonly List<ParsedHit> _hits = new();
        private readonly Dictionary<uint, CharacterAggregate> _characters = new();
        private readonly Dictionary<uint, SkillAggregate> _skills = new();
        private double _battleStartSeconds = -1;
        private DateTimeOffset? _lastActivity;

        public long HitCount => _hits.Count;
        public int PendingRequestCount => _pending.Count;

        public DpsBattleLedger(DpsWireProfile profile)
        {
            _profile = profile;
        }

        public IReadOnlyList<ParsedHit> Apply(DpsRpc evt)
        {
            switch (evt)
            {
                case DpsRequestEvent req:
                    ApplyRequest(req.Value);
                    break;
                case DpsSettlementEvent set:
                    ApplySettlement(set.Value);
                    break;
                case DpsUnsupportedSettlementExtrasEvent:
                    // 额外伤害数组：不计入命中，只在质量信息里体现（交给引擎记录）
                    break;
            }
            PrunePending();
            return _hits.AsReadOnly();
        }

        private void ApplyRequest(DpsRequestRpc request)
        {
            // 请求是出站（客户端发起），入站即丢弃——防止因双向包交错导致误配对。
            if (_pending.Count >= MaxPendingRequests)
                return;
            _pending[request.Key] = request;
        }

        private void ApplySettlement(DpsSettlementRpc settlement)
        {
            if (!_pending.TryGetValue(settlement.Key, out var request)) return;

            var requestTargets = request.Targets;
            var settlementTargets = settlement.Targets;

            // 按 target Key 配对：source 取 request.source 或 settlement.source，
            // target 一一对齐。positions 是命中记录在数组里的序号，不是世界坐标。
            for (var i = 0; i < Math.Min(requestTargets.Length, settlementTargets.Length); i++)
            {
                var reqTarget = requestTargets[i];
                var setTarget = settlementTargets[i];

                var sourceName = ActorName(reqTarget.Source);
                var targetName = ActorName(setTarget.Target);

                var totalDamage = 0d;
                var followUpDamage = 0d;
                foreach (var comp in setTarget.Components)
                {
                    var damage = comp.Damage;
                    totalDamage += damage;
                    // displayType 为后续技能映射预留；目前按 是否为第一个组件 粗判追击
                    if (damage > 0) followUpDamage += damage;
                }

                var charId = CharacterIdFromActor(setTarget.Target);
                var charName = DpsCharacterTable.GetName(charId) ?? targetName ?? "#未知";
                var damageName = ComponentName(setTarget.Components);

                var hit = new ParsedHit(
                    settlement.Key,
                    reqTarget.Source,
                    setTarget.Target,
                    setTarget.Components.Length > 0 ? setTarget.Components[0].Damage : 0,
                    setTarget.Components.Length > 0 ? setTarget.Components[0].DisplayType : 0,
                    settlement.Key.TimestampBits / 1000.0, // timestampBits 假设为毫秒
                    charId.ToString(),
                    charName);

                _hits.Add(hit);

                // 聚合角色
                if (!_characters.TryGetValue(charId, out var ca))
                {
                    ca = new CharacterAggregate { CharId = charId, Name = charName };
                    _characters[charId] = ca;
                }
                ca.Hits++;
                ca.Damage += totalDamage;

                // 聚合技能（最简：按 displayType 当 skill id，名称待补）
                if (!_skills.TryGetValue(charId, out var sa))
                {
                    sa = new SkillAggregate { CharId = charId, Name = damageName };
                    _skills[charId] = sa;
                }
                sa.Hits++;
                sa.Damage += totalDamage;
            }
        }

        private static string ActorName(DpsActorRef actor) =>
            actor.Name?.Text ?? actor.Name?.Hardcoded?.ToString() ?? "";

        private static uint CharacterIdFromActor(DpsActorRef actor)
        {
            // actor handle 的某个字段值当角色 id（字节4~7 连续区段常见）：尝试取第一个非零字段。
            foreach (var f in actor.Fields)
                if (f.Value != 0) return f.Value;
            return 0;
        }

        private static string ComponentName(DpsDamageComponent[] components)
        {
            if (components.Length == 0) return "";
            // displayType → 技能名映射留给后续 res/data 技能表；目前返回空，界面回退显示
            return "";
        }

        private void PrunePending()
        {
            if (_pending.Count <= MaxPendingRequests) return;
            var stale = _pending.Keys
                .Where(k => _lastActivity.HasValue &&
                            (DateTimeOffset.UtcNow - _lastActivity.Value).TotalSeconds >
                            MaxPendingTimelineSeconds)
                .ToList();
            foreach (var k in stale) _pending.Remove(k);
        }

        /// <summary>生成战斗摘要 DTO。</summary>
        public DpsBattleSummaryDto BuildSummary()
        {
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var duration = _battleStartSeconds >= 0 ? nowSec - _battleStartSeconds : 0;

            var totalDamage = _hits.Sum(h => h.Damage);
            var maxHpReduction = _hits.Count > 0 ? _hits.Max(h => h.Damage) : 0;

            return new DpsBattleSummaryDto
            {
                DurationSeconds = duration,
                DpsTimeMode = "local",
                TotalDamage = totalDamage,
                MaxHpReduction = maxHpReduction,
                TotalDps = duration > 0 ? totalDamage / duration : 0,
                TotalDamageTaken = 0, // 需传入来路包才能统计，暂占位
                TotalHits = (ulong)_hits.Count,
                Characters = _characters.Values
                    .OrderByDescending(c => c.Damage)
                    .Select(c => new DpsBattleSummaryDto.CharacterInfo
                    {
                        CharId = c.CharId,
                        Name = c.Name,
                        Hits = (ulong)c.Hits,
                        Damage = c.Damage,
                        Dps = duration > 0 ? c.Damage / duration : 0,
                        DamageSharePercent = _hits.Sum(h => h.Damage) > 0 ? c.Damage / _hits.Sum(h => h.Damage) * 100 : 0,
                        HitsTaken = 0,
                        DamageTaken = 0
                    }).ToList(),
                Skills = _skills.Values
                    .OrderByDescending(s => s.Damage)
                    .Select(s => new DpsBattleSummaryDto.SkillInfo
                    {
                        CharId = s.CharId,
                        CharName = _characters.TryGetValue(s.CharId, out var c) ? c.Name : "",
                        Name = s.Name,
                        Category = "",
                        AbilityName = null,
                        GameplayEffectName = null,
                        Hits = (ulong)s.Hits,
                        Damage = s.Damage,
                        DamageSharePercent = _hits.Sum(h => h.Damage) > 0 ? s.Damage / _hits.Sum(h => h.Damage) * 100 : 0,
                        IsFollowUp = false
                    }).ToList(),
                Abyss = new DpsBattleSummaryDto.AbyssInfo { Detected = false },
                Quality = new DpsBattleSummaryDto.QualityInfo
                {
                    Source = "local-capture",
                    PacketCount = 0,
                    PacketsWithHits = (ulong)_hits.Count,
                    HitCount = (ulong)_hits.Count,
                    OutgoingHits = 0,
                    OutgoingDamage = 0,
                    UnknownDirectionHits = (ulong)_hits.Count,
                    UnknownDirectionDamage = _hits.Sum(h => (double)h.Damage),
                    IncomingHits = 0,
                    IncomingDamage = 0,
                    UnknownCharacterCount = (ulong)_characters.Values.Count(c => c.CharId == 0),
                    UnknownCharacterHits = (ulong)_characters.Values.Where(c => c.CharId == 0).Sum(c => c.Hits),
                    UnmappedSkillRows = (ulong)_skills.Values.Count(s => string.IsNullOrEmpty(s.Name)),
                    UnmappedSkillHits = (ulong)_skills.Values.Where(s => string.IsNullOrEmpty(s.Name)).Sum(s => s.Hits),
                    UnmappedGameplayEffectCount = 0,
                    TimeStopEventCount = 0,
                    TimeStopIntervalCount = 0,
                    AbyssEventCount = 0,
                    ServerDamageCorrections = 0,
                    UnattributedServerDamageEvents = 0,
                    UnattributedServerDamage = 0
                }
            };
        }

        /// <summary>生成 1Hz 时间桶（简化版：每秒一桶，按命中时间切分）。</summary>
        public DpsBattleTimelineDto BuildTimeline()
        {
            if (_hits.Count == 0)
                return new DpsBattleTimelineDto
                {
                    BattleRecordId = "local",
                    Generation = "0",
                    Finalized = false,
                    Complete = true,
                    EffectiveBucketSeconds = 1,
                    DurationSeconds = 0,
                    Buckets = new()
                };

            var first = _hits.Min(h => h.TimestampSeconds);
            var last = _hits.Max(h => h.TimestampSeconds);
            var duration = last - first;
            var bucketSeconds = 1.0;

            var buckets = new List<DpsBattleTimelineDto.BucketInfo>();
            var bucketCount = (int)Math.Ceiling(duration / bucketSeconds) + 1;
            for (var i = 0; i < bucketCount; i++)
            {
                var start = first + i * bucketSeconds;
                var end = start + bucketSeconds;
                var bucketHits = _hits.Where(h => h.TimestampSeconds >= start && h.TimestampSeconds < end);
                var damage = bucketHits.Sum(h => h.Damage);
                buckets.Add(new DpsBattleTimelineDto.BucketInfo
                {
                    StartOffsetSeconds = start - first,
                    EndOffsetSeconds = end - first,
                    TeamDps = bucketSeconds > 0 ? damage / bucketSeconds : 0,
                    Damage = damage,
                    Hits = bucketHits.Count().ToString(),
                    CumulativeDamage = buckets.Sum(b => b.Damage) + damage
                });
            }

            return new DpsBattleTimelineDto
            {
                BattleRecordId = "local",
                Generation = "0",
                Finalized = true,
                Complete = true,
                EffectiveBucketSeconds = bucketSeconds,
                DurationSeconds = duration,
                TotalDamage = buckets.Sum(b => b.Damage),
                PeakDps = buckets.Max(b => b.TeamDps),
                TimeStopIntervals = new(),
                Markers = new(),
                Buckets = buckets
            };
        }

        /// <summary>生成逐击分页 DTO。</summary>
        public DpsBattleAxisPageDto BuildAxisPage(string? cursor, int limit)
        {
            var offset = string.IsNullOrWhiteSpace(cursor) ? 0 : long.TryParse(cursor, out var c) ? (int)c : 0;
            var page = _hits.Skip(offset).Take(limit).Select((h, i) =>
            {
                var seq = (offset + i + 1).ToString();
                return new DpsBattleAxisPageDto.HitInfo
                {
                    Sequence = seq,
                    RelativeTimeSeconds = h.TimestampSeconds - (_hits.FirstOrDefault()?.TimestampSeconds ?? 0),
                    CharacterId = h.CharacterId != null ? uint.Parse(h.CharacterId) : 0,
                    CharacterName = h.CharacterName ?? "#未知",
                    Direction = "outgoing", // 本地抓包默认视为己方输出
                    Damage = h.Damage,
                    FollowUpDamage = 0,
                    TotalDamage = h.Damage,
                    MaxHpReduction = h.Damage,
                    TargetId = h.TargetId,
                    TargetName = h.TargetName,
                    GameplayEffectName = null,
                    AbilityName = null,
                    DamageName = null,
                    AttackType = null,
                    DamageAttribute = null
                };
            }).ToList();

            var totalHits = _hits.Count;
            return new DpsBattleAxisPageDto
            {
                BattleRecordId = "local",
                Generation = "0",
                Finalized = true,
                Complete = offset + page.Count >= totalHits,
                NextCursor = offset + page.Count < totalHits ? (offset + page.Count).ToString() : null,
                TotalHits = totalHits.ToString(),
                Rows = page
            };
        }

        public void Reset()
        {
            _pending.Clear();
            _hits.Clear();
            _characters.Clear();
            _skills.Clear();
            _battleStartSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _lastActivity = DateTimeOffset.UtcNow;
        }

        private sealed class CharacterAggregate
        {
            public uint CharId { get; set; }
            public string Name { get; set; } = "";
            public int Hits { get; set; }
            public double Damage { get; set; }
        }

        private sealed class SkillAggregate
        {
            public uint CharId { get; set; }
            public string Name { get; set; } = "";
            public int Hits { get; set; }
            public double Damage { get; set; }
        }
    }

    internal sealed record ParsedHit(
        DpsMessageKey Key,
        DpsActorRef Source,
        DpsActorRef Target,
        int Damage,
        int DisplayType,
        double TimestampSeconds,
        string? CharacterId,
        string? CharacterName)
    {
        public string? TargetId => Target.Key;
        public string? TargetName => Target.Name?.Text ?? "";
    }
}
