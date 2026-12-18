using System.Buffers.Binary;

namespace TrustSP.Services.Dps.Local
{
    /// <summary>UE FName：hardcoded 打包 id 或文本 + 编号。</summary>
    internal sealed class DpsName : IEquatable<DpsName>
    {
        public uint? Hardcoded { get; }
        public string? Text { get; }
        public uint Number { get; }

        private DpsName(uint? hardcoded, string? text, uint number)
        {
            Hardcoded = hardcoded;
            Text = text;
            Number = number;
        }

        public static DpsName FromHardcoded(uint id) => new(id, null, 0);
        public static DpsName FromText(string text, uint number) => new(null, text, number);

        public bool Equals(DpsName? other) =>
            other is not null && Hardcoded == other.Hardcoded &&
            Text == other.Text && Number == other.Number;

        public override bool Equals(object? obj) => obj is DpsName other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Hardcoded, Text, Number);
    }

    /// <summary>
    /// Actor 引用。fields 是 (偏移, 值) 有序数组；判断是否同一 actor 用 Key，不用引用相等。
    /// </summary>
    internal sealed class DpsActorRef : IEquatable<DpsActorRef>
    {
        public byte Flags { get; }
        public DpsName? Name { get; }
        public (int Offset, uint Value)[] Fields { get; }

        public DpsActorRef(byte flags, DpsName? name, (int Offset, uint Value)[] fields)
        {
            Flags = flags;
            Name = name;
            Fields = fields;
        }

        /// <summary>稳定身份串：用于 source/target 归类与聚合归因。</summary>
        public string Key
        {
            get
            {
                if (Name is not null)
                    return $"N:{Name.Hardcoded?.ToString() ?? Name.Text}:{Name.Number}";
                return "F:" + string.Join(",", Fields.Select(f => $"{f.Offset}={f.Value:X8}"));
            }
        }

        public bool Equals(DpsActorRef? other) =>
            other is not null && Flags == other.Flags && Equals(Name, other.Name) &&
            Fields.Length == other.Fields.Length &&
            Fields.Zip(other.Fields).All(p => p.First == p.Second);

        public override bool Equals(object? obj) => obj is DpsActorRef other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Flags, Name, Key);
    }

    /// <summary>请求与结算的配对键，三者全等才算同一轮 RPC。</summary>
    internal readonly record struct DpsMessageKey(long Message, ulong TimestampBits, uint Channel);

    /// <summary>wire 中的包装字段（tag + 字节负载）。</summary>
    internal readonly record struct DpsWrapper(byte Tag, byte[] Data)
    {
        public uint U32(byte expectedTag)
        {
            if (Tag != expectedTag) throw new DpsWireException("UNSUPPORTED", $"wrapper tag {Tag} != {expectedTag}。");
            if (Data.Length != 4) throw new DpsWireException("INVALID_VALUE", "u32 wrapper 长度不是 4。");
            return BinaryPrimitives.ReadUInt32LittleEndian(Data);
        }

        public ulong U64(byte expectedTag)
        {
            if (Tag != expectedTag) throw new DpsWireException("UNSUPPORTED", $"wrapper tag {Tag} != {expectedTag}。");
            if (Data.Length != 8) throw new DpsWireException("INVALID_VALUE", "u64 wrapper 长度不是 8。");
            return BinaryPrimitives.ReadUInt64LittleEndian(Data);
        }
    }

    internal sealed record DpsRequestTarget(
        DpsActorRef Source,
        DpsActorRef Target,
        uint? EffectIndex,
        uint? HpBeforeBits,
        uint? MaxHpBits,
        uint? CalculatedDamageBits);

    internal sealed record DpsRequestRpc(DpsMessageKey Key, DpsRequestTarget[] Targets);

    internal sealed record DpsDamageComponent(int Damage, int DisplayType);

    internal sealed record DpsSettledTarget(
        DpsActorRef Target,
        uint CurrentHpBits,
        int DeadState,
        uint ShieldDamageBits,
        int LockTarget,
        DpsDamageComponent[] Components);

    internal sealed record DpsRecoveredTarget(DpsActorRef Target, uint CurrentHpBits);

    internal sealed record DpsSettlementRpc(
        DpsMessageKey Key,
        DpsActorRef Source,
        DpsSettledTarget[] Targets,
        DpsRecoveredTarget[] Recoveries);

    /// <summary>
    /// 按协议事实解码 Request / Settlement 两类 RPC body。
    /// 未知分支一律抛异常而非猜测，避免误归因产生假 DPS。
    /// </summary>
    internal static class DpsWireCodec
    {
        private const int MaxWrappers = 1024;
        private const int MaxWrapperBytes = 1024 * 1024;

        public static DpsRequestRpc DecodeRequest(ReadOnlySpan<byte> data, int bits, uint channel)
        {
            var r = new DpsBitReader(data, bits);
            r.Present();
            var header = ReadWrappers(ref r);
            if (header.Length != 4)
                throw new DpsWireException("UNSUPPORTED", $"request header wrapper 数量 {header.Length} != 4。");
            var message = (long)header[1].U64(7);
            var timestampBits = header[3].U64(13);
            r.Present();
            var count = r.Count(16, 8);
            var targets = new DpsRequestTarget[count];
            for (var i = 0; i < count; i++) targets[i] = ReadNetFight(ref r, message);
            r.Finish();
            return new DpsRequestRpc(new DpsMessageKey(message, timestampBits, channel), targets);
        }

        public static DpsSettlementRpc DecodeSettlement(ReadOnlySpan<byte> data, int bits, uint channel)
        {
            var r = new DpsBitReader(data, bits);
            r.Present();
            var message = (long)r.Take(64);
            var source = r.Actor();
            var targetCount = r.Count(16, 3);
            var targets = new DpsSettledTarget[targetCount];
            for (var i = 0; i < targetCount; i++)
            {
                var target = r.Actor();
                var currentHpBits = (uint)r.Take(32);
                var deadState = (int)r.Take(32);
                var shieldDamageBits = (uint)r.Take(32);
                var lockTarget = (int)r.Take(32);
                if (!float.IsFinite(BitConverter.Int32BitsToSingle((int)currentHpBits)) ||
                    !float.IsFinite(BitConverter.Int32BitsToSingle((int)shieldDamageBits)))
                    throw new DpsWireException("INVALID_VALUE", "settlement HP/护盾位不是有限浮点。");

                var raw = ReadWrappers(ref r);
                if (raw.Length % 2 != 0)
                    throw new DpsWireException("UNSUPPORTED", "settlement 组件数组长度不是偶数。");
                var components = new DpsDamageComponent[raw.Length / 2];
                for (var j = 0; j < components.Length; j++)
                {
                    var delta = (int)raw[j * 2].U32(6);
                    if (delta >= 0)
                        throw new DpsWireException("INVALID_VALUE", "伤害 delta 必须为正数取反。");
                    var damage = -delta;
                    var displayType = (int)raw[j * 2 + 1].U32(31);
                    components[j] = new DpsDamageComponent(damage, displayType);
                }
                targets[i] = new DpsSettledTarget(
                    target, currentHpBits, deadState, shieldDamageBits, lockTarget, components);
            }

            // 额外伤害数组目前未标定：非 0 明确拒绝，不静默丢数据。
            if (r.Count(16, 1) != 0)
                throw new DpsWireException("UNSUPPORTED_SETTLEMENT_EXTRAS", "settlement 含未支持的额外伤害数组。");

            var recoveryCount = r.Count(16, 36);
            var recoveries = new DpsRecoveredTarget[recoveryCount];
            for (var i = 0; i < recoveryCount; i++)
            {
                var target = r.Actor();
                var hpBits = (uint)r.Take(32);
                var hp = BitConverter.Int32BitsToSingle((int)hpBits);
                if (!float.IsFinite(hp) || hp < 0)
                    throw new DpsWireException("INVALID_VALUE", "recovery HP 非法。");
                recoveries[i] = new DpsRecoveredTarget(target, hpBits);
            }

            var timestampBits = r.Take(64);
            r.Take(3);
            r.Name();
            r.Finish();
            return new DpsSettlementRpc(
                new DpsMessageKey(message, timestampBits, channel), source, targets, recoveries);
        }

        private static DpsWrapper[] ReadWrappers(ref DpsBitReader r)
        {
            var n = r.Count(32, 40);
            if (n > MaxWrappers)
                throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 数量超限。");
            var result = new DpsWrapper[n];
            for (var i = 0; i < n; i++)
            {
                var tag = (byte)r.Take(8);
                if (tag is >= 36 and <= 38) r.Name();
                if (tag is 35 or 37)
                    throw new DpsWireException("UNSUPPORTED", $"wrapper tag {tag} 未支持。");
                var len = (int)r.Take(32);
                if (len > MaxWrapperBytes)
                    throw new DpsWireException("BUDGET_EXCEEDED", "wrapper 长度超限。");
                result[i] = new DpsWrapper(tag, r.Bytes(len));
            }
            return result;
        }

        private static uint? ReadCompact(ref DpsBitReader r)
        {
            var flags = r.Take(4);
            if ((flags & 2) != 0) r.Take(16);
            uint? effect = (flags & 4) != 0 ? (uint)r.Take(32) : null;
            if ((flags & 8) != 0) r.Take(16);
            return effect;
        }

        private static void ReadNestedMap(ref DpsBitReader r)
        {
            var n = r.Count(32, 32);
            for (var i = 0; i < n; i++) r.Take(32);
            for (var i = 0; i < n; i++)
            {
                r.Take(32);
                var children = r.Count(32, 8);
                r.Bytes(children);
                for (var j = 0; j < children; j++)
                {
                    var leaves = r.Count(32, 40);
                    r.Bytes(leaves);
                    for (var k = 0; k < leaves; k++) r.Take(32);
                }
            }
        }

        private static DpsRequestTarget ReadNetFight(ref DpsBitReader r, long message)
        {
            if (r.Take(8) != 6)
                throw new DpsWireException("UNSUPPORTED", "netfight 版本字节不是 6。");
            var values = ReadWrappers(ref r);
            ReadWrappers(ref r); //  opaque 诊断字段：只消费不解释
            if ((long)r.Take(64) != message)
                throw new DpsWireException("INVALID_VALUE", "netfight 内嵌 message 与 header 不一致。");
            var source = r.Actor();
            var target = r.Actor();
            var effectIndex = ReadCompact(ref r);

            var count = r.Count(32, 64);
            for (var i = 0; i < count; i++) r.Take(64);
            ReadNestedMap(ref r);
            count = r.Count(32, 4);
            for (var i = 0; i < count; i++) ReadCompact(ref r);
            ReadNestedMap(ref r);

            var branch = r.Take(4);
            var scalarCount = branch switch { 1 => 12, 2 => 4, _ => 0 };
            for (var i = 0; i < scalarCount; i++) r.Take(32);
            r.Take(5);
            if (r.Boolean()) r.String();
            for (var i = 0; i < 6; i++) r.Boolean();
            r.Take(2);
            r.Take(1);

            // HP 前置校验仅在 wrapper 布局完全匹配已知 profile 时才启用，防误读浮点。
            (byte Tag, int Len)[] healthProfile =
            {
                (17, 24), (12, 4), (12, 4), (12, 4), (13, 8),
                (12, 4), (12, 4), (8, 1), (1, 4), (1, 4), (12, 4)
            };
            var health = branch == 1 && values.Length == healthProfile.Length &&
                         values.Zip(healthProfile).All(p =>
                             p.First.Tag == p.Second.Tag && p.First.Data.Length == p.Second.Len);

            uint? FloatAt(int index)
            {
                if (!health || index >= values.Length) return null;
                uint raw;
                try { raw = values[index].U32(12); }
                catch (DpsWireException) { return null; }
                return float.IsFinite(BitConverter.Int32BitsToSingle((int)raw)) ? raw : null;
            }

            var hpBefore = FloatAt(2);
            if (hpBefore.HasValue && BitConverter.Int32BitsToSingle((int)hpBefore.Value) < 0) hpBefore = null;
            var maxHp = FloatAt(3);
            if (maxHp.HasValue && BitConverter.Int32BitsToSingle((int)maxHp.Value) <= 0) maxHp = null;

            return new DpsRequestTarget(source, target, effectIndex, hpBefore, maxHp, FloatAt(1));
        }
    }
}
