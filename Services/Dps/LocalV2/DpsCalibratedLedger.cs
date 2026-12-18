using TrustSP.Models.Dps;
using TrustSP.Services.Dps;

namespace TrustSP.Services.Dps.LocalV2
{
    /// <summary>
    /// 标定版账本：接收 DpsHit，按角色/技能/时间桶聚合，输出与界面一致的 DTO。
    /// 与旧账本的区别：直接吃字节偏移解出的命中，不做 request/settlement 位流配对。
    /// </summary>
    internal sealed class DpsCalibratedLedger
    {
        private const double BucketSeconds = 1.0;
        private readonly object _gate = new();
        private readonly List<DpsHit> _hits = new();
        private readonly Dictionary<uint, Agg> _chars = new();
        private readonly Dictionary<uint, Agg> _skills = new();
        private DateTimeOffset _start;
        private bool _started;

        public long HitCount { get { lock (_gate) return _hits.Count; } }

        public void Reset()
        {
            lock (_gate)
            {
                _hits.Clear(); _chars.Clear(); _skills.Clear();
                _start = DateTimeOffset.UtcNow; _started = true;
            }
        }

        public void Apply(DpsHit hit)
        {
            lock (_gate)
            {
                if (!_started) { _start = hit.Time; _started = true; }
                _hits.Add(hit);
                Add(_chars, hit.SourceId, hit.Damage, 0);
                if (hit.EffectIndex is uint e) Add(_skills, e, hit.Damage, hit.SourceId);
            }
        }

        private static void Add(Dictionary<uint, Agg> map, uint id, double damage, uint sourceCharId)
        {
            if (!map.TryGetValue(id, out var a)) map[id] = a = new Agg();
            a.Hits++; a.Damage += damage;
            if (sourceCharId != 0 && a.OwnerCharId == 0)
                a.OwnerCharId = sourceCharId;
        }

        public DpsBattleSummaryDto BuildSummary()
        {
            lock (_gate)
            {
                var duration = DateTimeOffset.UtcNow - _start;
                var secs = Math.Max(0, duration.TotalSeconds);

                // 实测：SourceId=0 是解不出玩家来源的伤害（boss/NPC 打角色），
                // 属于「承受伤害」，不能计进输出面板。输出与承受分开记账。
                var outgoing = _hits.Where(h => h.SourceId != 0).ToList();
                var incoming = _hits.Where(h => h.SourceId == 0).ToList();
                var total = outgoing.Sum(h => h.Damage);
                var taken = incoming.Sum(h => h.Damage);

                return new DpsBattleSummaryDto
                {
                    DurationSeconds = secs,
                    DpsTimeMode = "active",
                    TotalDamage = total,
                    TotalDamageTaken = taken,
                    MaxHpReduction = outgoing.Count > 0 ? outgoing.Max(h => h.Damage) : 0,
                    TotalDps = secs > 0 ? total / secs : 0,
                    TotalHits = (ulong)outgoing.Count,
                    Characters = _chars.Where(kv => kv.Key != 0)
                        .OrderByDescending(kv => kv.Value.Damage).Select(kv =>
                    {
                        var d = kv.Value;
                        return new DpsBattleSummaryDto.CharacterInfo
                        {
                            CharId = kv.Key,
                            Name = DpsCharacterTable.GetName(kv.Key) ?? $"#{kv.Key}",
                            Hits = (ulong)d.Hits,
                            Damage = d.Damage,
                            Dps = secs > 0 ? d.Damage / secs : 0,
                            DamageSharePercent = total > 0 ? d.Damage / total * 100 : 0
                        };
                    }).ToList(),
                    Skills = _skills.OrderByDescending(kv => kv.Value.Damage).Select(kv =>
                    {
                        var d = kv.Value;
                        var owner = d.OwnerCharId;
                        return new DpsBattleSummaryDto.SkillInfo
                        {
                            CharId = owner,
                            CharName = owner != 0 ? (DpsCharacterTable.GetName(owner) ?? $"#{owner}") : "",
                            Name = DpsSkillTable.GetDisplayName(kv.Key),
                            Hits = (ulong)d.Hits,
                            Damage = d.Damage,
                            DamageSharePercent = total > 0 ? d.Damage / total * 100 : 0
                        };
                    }).ToList(),
                    Abyss = new DpsBattleSummaryDto.AbyssInfo { Detected = false },
                    Quality = new DpsBattleSummaryDto.QualityInfo
                    {
                        Source = "local-calibrated",
                        HitCount = (ulong)_hits.Count,
                        OutgoingHits = (ulong)outgoing.Count,
                        OutgoingDamage = total,
                        IncomingHits = (ulong)incoming.Count,
                        IncomingDamage = taken,
                        UnknownCharacterCount = 0
                    }
                };
            }
        }

        public DpsBattleTimelineDto BuildTimeline()
        {
            lock (_gate)
            {
                // 时间线只画输出（承受伤害不属于团队 DPS）。
                var outgoing = _hits.Where(h => h.SourceId != 0).ToList();
                var buckets = Bucket(outgoing, _start);
                var peak = buckets.Count > 0 ? buckets.Max(b => b.TeamDps) : 0;
                return new DpsBattleTimelineDto
                {
                    BattleRecordId = "local-calibrated",
                    Generation = "v2",
                    Complete = true,
                    EffectiveBucketSeconds = BucketSeconds,
                    DurationSeconds = buckets.Count * BucketSeconds,
                    TotalDamage = outgoing.Sum(h => h.Damage),
                    PeakDps = peak,
                    Buckets = buckets
                };
            }
        }

        private static List<DpsBattleTimelineDto.BucketInfo> Bucket(List<DpsHit> hits, DateTimeOffset start)
        {
            var result = new List<DpsBattleTimelineDto.BucketInfo>();
            if (hits.Count == 0) return result;
            var grouped = hits.GroupBy(h => (int)Math.Floor((h.Time - start).TotalSeconds / BucketSeconds))
                              .OrderBy(g => g.Key);
            double cumulative = 0;
            foreach (var g in grouped)
            {
                var dmg = g.Sum(h => h.Damage);
                cumulative += dmg;
                result.Add(new DpsBattleTimelineDto.BucketInfo
                {
                    StartOffsetSeconds = g.Key * BucketSeconds,
                    EndOffsetSeconds = (g.Key + 1) * BucketSeconds,
                    Damage = dmg,
                    TeamDps = dmg / BucketSeconds,
                    Hits = g.Count().ToString(),
                    CumulativeDamage = cumulative
                });
            }
            return result;
        }

        public DpsBattleAxisPageDto BuildAxisPage(string? cursor, int limit)
        {
            lock (_gate)
            {
                var page = new DpsBattleAxisPageDto { Complete = true };
                var start = int.TryParse(cursor, out var c) ? c : 0;
                var seq = start;
                foreach (var hit in _hits.Skip(start).Take(limit))
                {
                    page.Rows.Add(new DpsBattleAxisPageDto.HitInfo
                    {
                        Sequence = (seq++).ToString(),
                        RelativeTimeSeconds = (hit.Time - _start).TotalSeconds,
                        CharacterId = hit.SourceId,
                        CharacterName = DpsCharacterTable.GetName(hit.SourceId) ?? $"#{hit.SourceId}",
                        // VM 只认 "outgoing"/"incoming"，与 exe 方案保持一致。
                        Direction = hit.SourceId == 0 ? "incoming" : "outgoing",
                        AbilityName = hit.EffectIndex is uint e
                            ? DpsSkillTable.GetDisplayName(e) : null,
                        Damage = hit.Damage,
                        TotalDamage = hit.Damage
                    });
                }
                page.TotalHits = _hits.Count.ToString();
                page.NextCursor = start + limit < _hits.Count ? (start + limit).ToString() : null;
                return page;
            }
        }

        private sealed class Agg { public long Hits; public double Damage; public uint OwnerCharId; }
    }
}
