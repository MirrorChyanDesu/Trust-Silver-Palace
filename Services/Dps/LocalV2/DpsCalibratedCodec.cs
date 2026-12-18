using System.Buffers.Binary;
using TrustSP.Services.Dps.Local;

namespace TrustSP.Services.Dps.LocalV2
{
    /// <summary>一条已解码的伤害命中。字段全部来自真实抓包标定的字节偏移与位流解析。</summary>
    internal sealed record DpsHit(
        long Message,
        uint SourceId,
        uint TargetId,
        double Damage,
        float HpAfter,
        uint? EffectIndex,
        DateTimeOffset Time);

    /// <summary>
    /// 标定版 wire 解码器：直接处理传输层吐出的字段 payload。
    /// 不依赖 v0.4.7 的 wrappers 位流布局（当前版本已变），改用实测字节偏移：
    ///   结算 payload：source actor 走位流解析（文本名=角色ID），HP@52(float32)，伤害@81(int32 负值取反)。
    ///   请求 payload：header 4 个 wrapper，message=header[1].u64(7)，netfight 内 effect_index=技能ID。
    /// </summary>
    internal sealed class DpsCalibratedCodec
    {
        private readonly DpsWireLayout _layout;
        private readonly Dictionary<long, uint> _requestEffects = new();
        private const int MaxTrackedRequests = 4096;

        public DpsCalibratedCodec(DpsWireLayout layout)
        {
            if (!layout.IsValid)
                throw new DpsWireException("INVALID_VALUE", "wire layout 非法。");
            _layout = layout;
        }

        public void Reset() => _requestEffects.Clear();

        /// <summary>解请求字段（出站）：提取 message 与 effect_index，缓存供结算配对。</summary>
        public void DecodeRequest(ReadOnlySpan<byte> payload, int bits)
        {
            var r = new DpsBitReader(payload, bits);
            r.Present();
            var header = ReadWrappers(ref r);
            if (header.Count != 4) return;

            long MessageOf(int idx, byte tag)
            {
                var w = header[idx];
                if (w.Tag != tag || w.Data.Length < 8)
                    throw new DpsWireException("INVALID_VALUE", "header tag 不匹配。");
                return BinaryPrimitives.ReadInt64LittleEndian(w.Data.AsSpan(0, 8));
            }
            var message = MessageOf(1, 7);

            r.Present();
            var count = r.Count(16, 8);
            for (var i = 0; i < count; i++)
            {
                var tag = r.Take(8);
                if (tag != _layout.NetfightTag && tag != 6) return;
                ReadWrappers(ref r); // values
                ReadWrappers(ref r); // diagnostics
                if ((long)r.Take(64) != message) return;
                r.Actor(); // source
                r.Actor(); // target
                var effect = ReadCompact(ref r);
                if (effect is uint e)
                {
                    _requestEffects[message] = e;
                    if (_requestEffects.Count > MaxTrackedRequests)
                        _requestEffects.Clear();
                }
                // 后续 netfight 尾部字段不影响归因，跳过解析。
            }
        }

        /// <summary>解结算字段（入站）：一条或多条命中记录。</summary>
        public IReadOnlyList<DpsHit> DecodeSettlement(ReadOnlySpan<byte> payload, int bits)
        {
            var result = new List<DpsHit>();
            if (payload.Length < Math.Max(_layout.HpByteOffset, _layout.DamageByteOffset) + 4)
                return result;

            var r = new DpsBitReader(payload, bits);
            try
            {
                // 只解到 source actor —— 这是归因所需的全部位流信息。
                // 后续 target 的 wrappers 布局在当前版本已变，不再位流解析，
                // 改为直接使用实测字节偏移取 HP/伤害（Python 探针已验证准确性）。
                r.Present();
                var message = (long)r.Take(64);
                var source = r.Actor();
                var sourceId = ActorId(source);

                var hpBits = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(_layout.HpByteOffset, 4));
                var hp = BitConverter.Int32BitsToSingle(hpBits);
                var rawDamage = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(_layout.DamageByteOffset, 4));
                var damage = -(double)rawDamage;

                // 异常值守卫：伤害必须为正且在合理上限内；HP 必须有限且非负。
                if (rawDamage >= 0 || damage > 100_000_000 || !float.IsFinite(hp) || hp < 0)
                    return result;

                var effect = _requestEffects.TryGetValue(message, out var e) ? e : (uint?)null;
                result.Add(new DpsHit(message, sourceId, 0, damage, hp, effect,
                    DateTimeOffset.UtcNow));
            }
            catch (DpsWireException)
            {
                // 单条结算解析失败不影响整场记账，丢弃即可。
            }
            return result;
        }

        private static uint ActorId(DpsActorRef actor)
        {
            if (actor.Name?.Text is string t && uint.TryParse(t, out var id)) return id;
            if (actor.Name is not null)
            {
                // hardcoded 名或带数字的文本：优先数字后缀。
                if (actor.Name.Number != 0) return actor.Name.Number;
                if (actor.Name.Hardcoded is uint h) return h;
            }
            return 0; // 0 = 未知来源（对应样本里的 "none" 14 条）
        }

        private static uint? ReadCompact(ref DpsBitReader r)
        {
            var flags = r.Take(4);
            if ((flags & 2) != 0) r.Take(16);
            uint? effect = (flags & 4) != 0 ? (uint)r.Take(32) : null;
            if ((flags & 8) != 0) r.Take(16);
            return effect;
        }

        private static List<(byte Tag, byte[] Data)> ReadWrappers(ref DpsBitReader r)
        {
            var n = r.Count(32, 40);
            var list = new List<(byte, byte[])>(n);
            for (var i = 0; i < n; i++)
            {
                var tag = (byte)r.Take(8);
                if (tag is >= 36 and <= 38) r.Name();
                if (tag is 35 or 37) throw new DpsWireException("UNSUPPORTED", "wrapper tag 不支持。");
                var len = (int)r.Take(32);
                if (len < 0 || len > 1024 * 1024) throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 长度越界。");
                list.Add((tag, r.Bytes(len)));
            }
            return list;
        }

        private static void SkipWrappers(ref DpsBitReader r)
        {
            var n = r.Count(32, 40);
            for (var i = 0; i < n; i++)
            {
                var tag = (byte)r.Take(8);
                if (tag is >= 36 and <= 38) r.Name();
                if (tag is 35 or 37) throw new DpsWireException("UNSUPPORTED", "wrapper tag 不支持。");
                var len = (int)r.Take(32);
                if (len < 0 || len > 1024 * 1024) throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 长度越界。");
                r.Bytes(len);
            }
        }
    }
}
