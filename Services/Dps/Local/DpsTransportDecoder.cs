using System.Numerics;

namespace TrustSP.Services.Dps.Local
{
    internal abstract record DpsRpc;
    internal sealed record DpsRequestEvent(DpsRequestRpc Value) : DpsRpc;
    internal sealed record DpsSettlementEvent(DpsSettlementRpc Value) : DpsRpc;
    internal sealed record DpsUnsupportedSettlementExtrasEvent : DpsRpc;

    /// <summary>
    /// UE 传输层：UDP datagram → prefix 校验 → 内层 word/history → Bunch 拆帧 →
    /// 分片重组 → 内容块按 field index 分发。
    /// </summary>
    internal sealed class DpsTransportDecoder
    {
        private const int MaxDatagramBytes = 65535;
        private const int MaxContentBits = 8 * 1024 * 1024;
        private const int MaxReliableWindow = 256;
        private const int SequenceModulusReliable = 1024;
        private const int SequenceModulusUnreliable = 16384;

        private readonly DpsWireProfile _profile;
        private readonly Pending?[] _pending = new Pending?[2];
        private readonly List<Bunch>[] _reliableSeen = { new(), new() };

        public bool SawChannel { get; private set; }

        /// <summary>
        /// 原始字段观察者（LocalV2 自研引擎用）：非空时，Message() 解出每个字段的
        /// (fieldIndex, payload, bits, inbound) 后直接回调并跳过旧 wire 解码。
        /// 为空时本类行为与历史版本完全一致，不影响任何现有调用方。
        /// </summary>
        public Action<int, byte[], int, bool>? RawFieldObserver { get; set; }

        /// <summary>
        /// LocalV2 专用：无关 UDP 流量用游戏协议解码必然失败。
        /// 开启后所有 wire 校验失败都走无异常早退（DpsBitReader.Failed），
        /// VS 输出窗口不再刷第一机会异常，抓包线程也不再被调试器拖慢。
        /// 默认 false，保持旧调用方行为不变。
        /// </summary>
        public bool SilentOnWireError { get; set; }

        public DpsTransportDecoder(DpsWireProfile profile)
        {
            if (!profile.IsValid)
                throw new DpsWireException("INVALID_VALUE", "wire profile 参数非法。");
            _profile = profile;
        }

        public bool HasIncompleteFragments => _pending.Any(p => p is not null);

        public void Clear()
        {
            _pending[0] = _pending[1] = null;
            _reliableSeen[0].Clear();
            _reliableSeen[1].Clear();
        }

        public IReadOnlyList<DpsRpc> Datagram(ReadOnlySpan<byte> data, bool inbound)
        {
            // 兜底：静默模式下 DpsWireCodec 等旧路径仍可能抛，这里统一吞掉。
            // 正常游戏包走 Failed 早退，根本不会抛，所以调试器不会再逐条打印。
            if (!SilentOnWireError) return DatagramCore(data, inbound);
            try { return DatagramCore(data, inbound); }
            catch (DpsWireException) { return Array.Empty<DpsRpc>(); }
            catch (FormatException) { return Array.Empty<DpsRpc>(); }
        }

        private IReadOnlyList<DpsRpc> DatagramCore(ReadOnlySpan<byte> data, bool inbound)
        {
            SawChannel = false;
            if (data.Length > MaxDatagramBytes)
            {
                if (SilentOnWireError) return Array.Empty<DpsRpc>();
                throw new DpsWireException("BUDGET_EXCEEDED", "datagram 超过 65535 字节。");
            }

            // 静默模式下对"必然非法"的包直接早退，不做任何启发式丢包。
            int outerLength;
            if (SilentOnWireError)
            {
                outerLength = SilentTermination(data, out var outerOk);
                if (!outerOk || outerLength < 6) return Array.Empty<DpsRpc>();
            }
            else outerLength = Termination(data);
            var outer = new DpsBitReader(data, outerLength, SilentOnWireError);
            var prefix = (byte)outer.Take(6);
            if (outer.Failed) return Array.Empty<DpsRpc>();

            // 登录期的非数据分支：控制包，不含 Bunch 流，必须跳过而非误解析。
            if (prefix == (_profile.ComponentPrefix | 32) && (_profile.ComponentPrefix & 32) == 0)
                return Array.Empty<DpsRpc>();
            if (prefix != _profile.ComponentPrefix)
            {
                if (SilentOnWireError) return Array.Empty<DpsRpc>();
                throw new DpsWireException("UNSUPPORTED", $"prefix {prefix} != {_profile.ComponentPrefix}。");
            }

            var intermediate = outer.Blob(outerLength - 6);
            if (outer.Failed) return Array.Empty<DpsRpc>();
            int innerLength;
            if (SilentOnWireError)
            {
                innerLength = SilentTermination(intermediate, out var innerOk);
                if (!innerOk || innerLength < 32) return Array.Empty<DpsRpc>();
            }
            else innerLength = Termination(intermediate);
            var r = new DpsBitReader(intermediate, innerLength, SilentOnWireError);
            var word = (uint)r.Take(32);
            if (r.Failed) return Array.Empty<DpsRpc>();
            var history = (word & 15) + 1;
            if (history > 8)
            {
                if (SilentOnWireError) return Array.Empty<DpsRpc>();
                throw new DpsWireException("UNSUPPORTED", $"history {history} 超出 8。");
            }
            for (var i = 0; i < history; i++) r.Take(32);

            if (r.Take(1) != 0)
            {
                r.Bounded(1024);
                if (r.Take(1) != 0 && inbound) r.Take(8);
            }
            if (r.Failed) return Array.Empty<DpsRpc>();

            var bunches = new List<Bunch>();
            while (r.Position < r.Length)
            {
                var control = r.Take(1) != 0;
                var open = control && r.Take(1) != 0;
                var close = control && r.Take(1) != 0;
                if (close) r.Bounded(15);
                r.Take(1);
                var reliable = r.Take(1) != 0;
                var channel = r.Packed();
                var exports = r.Take(1) != 0;
                var mustMap = r.Take(1) != 0;
                var partial = r.Take(1) != 0;
                var sequence = reliable ? r.Bounded(1024) : word >> 18;
                var initial = partial && r.Take(1) != 0;
                var aux = partial && r.Take(1) != 0;
                var finalPart = partial && r.Take(1) != 0;
                if (r.Failed) return Array.Empty<DpsRpc>();

                if (open || reliable)
                {
                    var bunchName = r.Name();
                    if (r.Failed) return Array.Empty<DpsRpc>();
                    if (bunchName.Hardcoded is uint hardcode && hardcode >= 0x2BF)
                    {
                        if (SilentOnWireError) return Array.Empty<DpsRpc>();
                        throw new DpsWireException("INVALID_VALUE", "Bunch name hardcoded id 越界。");
                    }
                }

                var bits = (int)r.Bounded(8192);
                var payload = r.Blob(bits);
                if (r.Failed) return Array.Empty<DpsRpc>();
                if (channel == _profile.Channel)
                {
                    bunches.Add(new Bunch(payload, bits, sequence, reliable, exports,
                        mustMap, open, partial, initial, finalPart, aux));
                }
            }

            var result = new List<DpsRpc>();
            SawChannel = bunches.Count > 0;
            foreach (var bunch in bunches)
            {
                if (IsReliableDuplicate(bunch, inbound)) continue;

                if (!bunch.Partial)
                {
                    if (!bunch.Exports && bunch.Bits > 0)
                        result.AddRange(Message(bunch.Data, bunch.Bits,
                            bunch.MustMap, bunch.Open, inbound));
                    continue;
                }

                var slot = inbound ? 1 : 0;
                if (bunch.Initial)
                {
                    // 上一组未收到 FinalPart（网络丢包）时，新分组直接覆盖即可。
                    // 这是 UDP 的正常现象，不应抛异常刷屏。
                    _pending[slot] = new Pending
                    {
                        Data = Array.Empty<byte>(),
                        Bits = 0,
                        Sequence = bunch.Sequence,
                        Reliable = bunch.Reliable,
                        Open = bunch.Open
                    };
                }

                // 非 initial 分片没有待重组分组：说明该组的 initial 丢了，静默跳过。
                var pending = _pending[slot];
                if (pending is null) continue;
                if (!bunch.Initial)
                {
                    var modulus = bunch.Reliable ? SequenceModulusReliable : SequenceModulusUnreliable;
                    var delta = (bunch.Sequence + modulus - pending.Sequence) % modulus;
                    if (pending.Reliable != bunch.Reliable
                        || (delta != 1 && (bunch.Reliable || delta != 0)))
                    {
                        // 中间分片丢失或可靠性标记冲突：整组作废，等下一个 initial。
                        _pending[slot] = null;
                        continue;
                    }
                }

                if (!bunch.Exports)
                {
                    if (!bunch.FinalPart && !bunch.Aux && bunch.Bits % 8 != 0)
                    {
                        _pending[slot] = null;
                        continue;
                    }
                    if (!Append(ref pending.Data, pending.Bits, bunch.Data, bunch.Bits))
                        return Array.Empty<DpsRpc>();
                    pending.Bits += bunch.Bits;
                }
                pending.Sequence = bunch.Sequence;

                if (bunch.FinalPart)
                {
                    //   关键修复：收尾后必须清空槽位，否则下一组 initial 永远
                    //   看到"未完成分组"，并连锁产生大量"非 initial 无待重组"错误。
                    _pending[slot] = null;
                    if (pending.Bits > 0)
                        result.AddRange(Message(pending.Data, pending.Bits,
                            bunch.MustMap, pending.Open, inbound));
                }
                else
                {
                    _pending[slot] = pending;
                }
            }
            return result;
        }

        private bool IsReliableDuplicate(Bunch bunch, bool inbound)
        {
            if (!bunch.Reliable) return false;
            var seen = _reliableSeen[inbound ? 1 : 0];
            var previous = seen.FirstOrDefault(b => b.Sequence == bunch.Sequence);
            if (previous is not null)
                // 重传内容不同（可能是乱序或重传覆盖）：静默跳过，不刷异常。
                return true;
            if (seen.Count == MaxReliableWindow) seen.RemoveAt(0);
            seen.Add(bunch);
            return false;
        }

        private IReadOnlyList<DpsRpc> Message(
            ReadOnlySpan<byte> data, int bits, bool mustMap, bool open, bool inbound)
        {
            var r = new DpsBitReader(data, bits, SilentOnWireError);
            if (r.Failed) return Array.Empty<DpsRpc>();
            if (mustMap)
            {
                if (!inbound)
                {
                    if (SilentOnWireError) return Array.Empty<DpsRpc>();
                    throw new DpsWireException("UNSUPPORTED", "must_map 出现在出站包。");
                }
                var n = (int)r.Take(16);
                if (r.Failed) return Array.Empty<DpsRpc>();
                if (n > 1024)
                {
                    if (SilentOnWireError) return Array.Empty<DpsRpc>();
                    throw new DpsWireException("BUDGET_EXCEEDED", "must_map 数量超限。");
                }
                for (var i = 0; i < n; i++)
                {
                    r.Packed64();
                    if (r.Failed) return Array.Empty<DpsRpc>();
                }
            }

            if (open)
            {
                var guid = NetObject(ref r);
                if (r.Failed) return Array.Empty<DpsRpc>();
                if (guid != 0 && (guid & 1) == 0)
                {
                    NetObject(ref r);   // archetype
                    NetObject(ref r);   // level
                    SpawnVector(ref r);
                    if (r.Take(1) != 0)
                        for (var i = 0; i < 3; i++) if (r.Take(1) != 0) r.Take(16);
                    SpawnVector(ref r); // scale
                    SpawnVector(ref r); // velocity
                    if (r.Failed) return Array.Empty<DpsRpc>();
                }
            }

            var result = new List<DpsRpc>();
            while (r.Position < r.Length)
            {
                var layout = r.Take(1) != 0;
                var actor = r.Take(1) != 0;
                var deleted = false;
                if (!actor)
                {
                    NetObject(ref r);
                    if (inbound && r.Take(1) == 0)
                    {
                        deleted = r.Take(1) != 0;
                        if (deleted)
                            r.Take(8);
                        else
                        {
                            deleted = NetObject(ref r) == 0;
                            if (!deleted && r.Take(1) == 0) NetObject(ref r);
                        }
                    }
                }
                if (r.Failed) return Array.Empty<DpsRpc>();

                var count = deleted ? 0 : (int)r.Packed();
                var payload = r.Blob(count);
                if (r.Failed) return Array.Empty<DpsRpc>();
                if (!actor || layout || deleted) continue;

                var f = new DpsBitReader(payload, count, SilentOnWireError);
                while (f.Position < f.Length)
                {
                    var index = f.Bounded(_profile.FieldUpperExclusive);
                    var rawBits = (int)f.Packed();
                    var raw = f.Blob(rawBits);
                    if (f.Failed) return Array.Empty<DpsRpc>();

                    // LocalV2 原始字段通道：把 wire payload 原样交给上层按字节偏移解码，
                    // 绕开 v0.4.7 位流 wrappers 结构与当前游戏版本的差异。
                    if (RawFieldObserver is not null)
                    {
                        RawFieldObserver((int)index, raw, rawBits, inbound);
                        continue;
                    }

                    if (index == _profile.RequestIndex)
                    {
                        if (inbound)
                        {
                            if (SilentOnWireError) continue;
                            throw new DpsWireException("INVALID_VALUE", "request RPC 不应是入站。");
                        }
                        result.Add(new DpsRequestEvent(
                            DpsWireCodec.DecodeRequest(raw, rawBits, _profile.Channel)));
                    }
                    else if (index == _profile.SettlementIndex)
                    {
                        if (!inbound)
                        {
                            if (SilentOnWireError) continue;
                            throw new DpsWireException("INVALID_VALUE", "settlement RPC 不应是出站。");
                        }
                        try
                        {
                            result.Add(new DpsSettlementEvent(
                                DpsWireCodec.DecodeSettlement(raw, rawBits, _profile.Channel)));
                        }
                        catch (DpsWireException ex) when (ex.DomainCode == "UNSUPPORTED_SETTLEMENT_EXTRAS")
                        {
                            result.Add(new DpsUnsupportedSettlementExtrasEvent());
                        }
                    }
                }
            }
            return result;
        }

        private ulong NetObject(ref DpsBitReader r, int depth = 0)
        {
            if (depth > 16)
            {
                if (SilentOnWireError) { r.MarkFailed(); return 0; }
                throw new DpsWireException("BUDGET_EXCEEDED", "net object 递归过深。");
            }
            var guid = r.Packed64();
            if (r.Failed) return 0;
            if (guid == 1)
            {
                var flags = r.Take(8);
                if ((flags & 1) != 0)
                {
                    NetObject(ref r, depth + 1);
                    r.String();
                    if ((flags & 4) != 0) r.Take(32);
                }
            }
            return guid;
        }

        private void SpawnVector(ref DpsBitReader r)
        {
            if (r.Take(1) == 0) return;
            if (r.Failed) return;
            if (r.Take(1) == 0)
            {
                for (var i = 0; i < 3; i++) r.Take(64);
                return;
            }
            var header = r.Bounded(128);
            var width = (int)(header & 63);
            if (width == 0) width = (header & 64) != 0 ? 64 : 32;
            for (var i = 0; i < 3; i++) r.Take(width);
        }

        /// <summary>
        /// 静默模式专用：不抛异常的终止位计算。校验失败时 ok=false。
        /// 只用于"必然非法"的早退，合法包走原有 Termination，解析路径完全不变。
        /// </summary>
        private static int SilentTermination(ReadOnlySpan<byte> data, out bool ok)
        {
            if (data.Length == 0 || data[^1] == 0)
            {
                ok = false;
                return 0;
            }
            ok = true;
            var leadingZeros = BitOperations.LeadingZeroCount((uint)data[^1]) - 24;
            return (data.Length - 1) * 8 + 7 - leadingZeros;
        }

        /// <summary>datagram 末字节为终止字节：最高 1 位的位置决定有效位数。</summary>
        private static int Termination(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) throw new DpsWireException("TRUNCATED", "空 datagram。");
            var last = data[^1];
            if (last == 0) throw new DpsWireException("INVALID_VALUE", "终止字节为 0。");
            var leadingZeros = BitOperations.LeadingZeroCount((uint)last) - 24;
            return (data.Length - 1) * 8 + 7 - leadingZeros;
        }

        private bool Append(ref byte[] dst, int offset, ReadOnlySpan<byte> src, int bits)
        {
            if (offset + bits > MaxContentBits)
            {
                if (SilentOnWireError) return false;
                throw new DpsWireException("BUDGET_EXCEEDED", "分片重组超过 8MiB。");
            }
            Array.Resize(ref dst, (offset + bits + 7) / 8);
            for (var i = 0; i < bits; i++)
                dst[(offset + i) >> 3] |= (byte)(((src[i >> 3] >> (i & 7)) & 1) << ((offset + i) & 7));
            return true;
        }

        private sealed class Bunch : IEquatable<Bunch>
        {
            public byte[] Data { get; }
            public int Bits { get; }
            public uint Sequence { get; }
            public bool Reliable { get; }
            public bool Exports { get; }
            public bool MustMap { get; }
            public bool Open { get; }
            public bool Partial { get; }
            public bool Initial { get; }
            public bool FinalPart { get; }
            public bool Aux { get; }

            public Bunch(byte[] data, int bits, uint sequence, bool reliable, bool exports,
                bool mustMap, bool open, bool partial, bool initial, bool finalPart, bool aux)
            {
                Data = data;
                Bits = bits;
                Sequence = sequence;
                Reliable = reliable;
                Exports = exports;
                MustMap = mustMap;
                Open = open;
                Partial = partial;
                Initial = initial;
                FinalPart = finalPart;
                Aux = aux;
            }

            public bool Equals(Bunch? other) =>
                other is not null && Bits == other.Bits && Sequence == other.Sequence &&
                Reliable == other.Reliable && Exports == other.Exports && MustMap == other.MustMap &&
                Open == other.Open && Partial == other.Partial && Initial == other.Initial &&
                FinalPart == other.FinalPart && Aux == other.Aux && Data.AsSpan().SequenceEqual(other.Data);

            public override bool Equals(object? obj) => obj is Bunch other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Sequence, Bits, Reliable);
        }

        private sealed class Pending
        {
            public byte[] Data = Array.Empty<byte>();
            public int Bits;
            public uint Sequence;
            public bool Reliable;
            public bool Open;
        }
    }
}
