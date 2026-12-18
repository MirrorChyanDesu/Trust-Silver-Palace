using System;
using System.Collections.Generic;
using System.Numerics;

namespace TrustSP.Services.Position
{
    /// <summary>
    /// 抓包坐标解码：UE 复制流 → Transport 拆帧 → field 87 → 动态位宽三轴 (X,Y,Z) 厘米。
    /// 位布局（2026-12-08 全图 + 跳跃包验证）：
    ///   固定开销 41 位，w = (usedBits - 41) / 3，三轴各读 w 位有符号 @ bit 8 / 8+w / 8+2w。
    ///   实测 w=16/17/18/19/20。prefix 与端口随重连变化，需自动探测（PositionService 负责）。
    /// 本文件自包含、不依赖 DPS 命名空间，避免改动现有抓包代码。
    ///
    /// 容错策略：解析无关 UDP 包是**预期行为**（海量流量里只有少数含坐标），
    /// 位读取越界一律置 Failed 静默返回，**不抛异常**——否则 VS 调试器会把每个
    /// first-chance FormatException 显示出来，造成刷屏。
    /// </summary>
    internal static class PositionDecoder
    {
        public const int CoordinateFieldIndex = 87;

        /// <summary>field18：世界组签名（inbound）。实测三种签名，头部 hash 稳定，见 world_profiles.json。</summary>
        public const int MapGroupFieldIndex = 18;

        internal sealed record WireProfile(byte Prefix, uint Channel, uint FieldUpper, ushort ServerPort)
        {
            public bool IsValid => Prefix < 64 && Channel < 64 && FieldUpper >= 2 && FieldUpper <= 65536;
        }

        internal readonly record struct WorldPoint(int X, int Y, int Z, int UsedBits, int Width);

        // ---------- LSB-first 位读取（越界静默失败，不抛异常） ----------
        internal ref struct BitReader
        {
            private readonly ReadOnlySpan<byte> _d;
            public int Position { get; private set; }
            public int Length { get; }
            public bool Failed { get; private set; }

            public BitReader(ReadOnlySpan<byte> data, int bitLength)
            {
                _d = data;
                if (bitLength < 0 || bitLength > data.Length * 8) { Failed = true; Length = 0; Position = 0; return; }
                Length = bitLength; Position = 0;
            }

            public ulong Take(int n)
            {
                if (Failed) return 0;
                if (n < 0 || n > 64 || n > Length - Position) { Failed = true; return 0; }
                ulong v = 0;
                for (var i = 0; i < n; i++)
                {
                    var b = Position + i;
                    v |= (ulong)((_d[b >> 3] >> (b & 7)) & 1) << i;
                }
                Position += n;
                return v;
            }

            public uint Packed()
            {
                uint v = 0;
                for (var i = 0; i < 5; i++)
                {
                    var b = (byte)Take(8);
                    if (Failed) return 0;
                    v |= (uint)(b >> 1) << (7 * i);
                    if ((b & 1) == 0) return v;
                }
                Failed = true;
                return 0;
            }

            public ulong Packed64()
            {
                ulong v = 0;
                for (var i = 0; i < 10; i++)
                {
                    var b = Take(8);
                    if (Failed) return 0;
                    v |= (b >> 1) << (i * 7);
                    if ((b & 1) == 0) return v;
                }
                Failed = true;
                return 0;
            }

            public uint Bounded(uint max)
            {
                uint v = 0, mask = 1;
                while (v + mask < max && !Failed) { v |= (uint)Take(1) * mask; mask <<= 1; }
                return v;
            }

            public byte[] Blob(int n)
            {
                if (Failed) return Array.Empty<byte>();
                if (n < 0 || n > Length - Position) { Failed = true; return Array.Empty<byte>(); }
                var data = new byte[(n + 7) / 8];
                for (var i = 0; i < data.Length; i++) data[i] = (byte)Take(Math.Min(n - i * 8, 8));
                return data;
            }

            private string ReadString()
            {
                var n = (int)Take(32);
                if (Failed) return string.Empty;
                if (n < 0) n = -n;
                if (n > 4096) { Failed = true; return string.Empty; }
                if (n == 0) return string.Empty;
                var bytes = Blob(n * 8);
                if (Failed) return string.Empty;
                return System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Max(0, bytes.Length - 1));
            }

            public string Name()
            {
                if (Failed) return string.Empty;
                if (Take(1) == 1) return string.Empty; // hardcoded
                var s = ReadString();
                Take(32);
                return s;
            }

            public ulong NetObject(int depth = 0)
            {
                if (Failed) return 0;
                if (depth > 16) { Failed = true; return 0; }
                var guid = Packed64();
                if (Failed) return 0;
                if (guid == 1)
                {
                    var flags = (byte)Take(8);
                    if ((flags & 1) != 0) { NetObject(depth + 1); ReadString(); if ((flags & 4) != 0) Take(32); }
                }
                return guid;
            }

            public void SpawnVector()
            {
                if (Failed) return;
                if (Take(1) == 0) return;
                if (Failed) return;
                if (Take(1) == 0) { Take(64); Take(64); Take(64); return; }
                if (Failed) return;
                var header = Bounded(128);
                if (Failed) return;
                var width = (int)(header & 63);
                if (width == 0) width = (header & 64) != 0 ? 64 : 32;
                Take(width); Take(width); Take(width);
            }
        }

        /// <summary>返回有效位数；非 UE 包返回 -1（不抛异常）。</summary>
        private static int Termination(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) return -1;
            var last = data[^1];
            if (last == 0) return -1;
            var lz = BitOperations.LeadingZeroCount((uint)last) - 24;
            return (data.Length - 1) * 8 + 7 - lz;
        }

        /// <summary>
        /// UE 传输层解码器（有状态：持有跨 datagram 的分片重组槽位）。
        /// 与 DpsTransportDecoder.RawFieldObserver 同构，但 prefix/channel 可随探测变化。
        /// </summary>
        internal sealed class Transport
        {
            private const int MaxContentBits = 8 * 1024 * 1024;
            private const int SeqModReliable = 1024;
            private const int SeqModUnreliable = 16384;

            private sealed class Pending
            {
                public byte[] Data = Array.Empty<byte>();
                public int Bits;
                public uint Seq;
                public bool Reliable;
                public bool Open;
                public bool MustMap;
            }
            private readonly Pending?[] _pending = new Pending?[2];
            private readonly List<uint>[] _seenReliable = { new(), new() };

            public void Clear()
            {
                _pending[0] = _pending[1] = null;
                _seenReliable[0].Clear(); _seenReliable[1].Clear();
            }

            /// <summary>解一个 UDP datagram，回调每个 field 的 (index, raw, usedBits, inbound)。</summary>
            public void ParseFields(
                ReadOnlySpan<byte> data, WireProfile profile, bool inbound,
                Action<int, byte[], int, bool> onField)
            {
                var outerLen = Termination(data);
                if (outerLen < 6) return;
                var outer = new BitReader(data, outerLen);
                if ((byte)outer.Take(6) != profile.Prefix) return;
                var inter = outer.Blob(outerLen - 6);
                if (outer.Failed || inter.Length == 0) return;
                var innerLen = Termination(inter);
                if (innerLen < 32) return;
                var r = new BitReader(inter, innerLen);
                var word = (uint)r.Take(32);
                if (r.Failed) return;
                var history = (word & 15) + 1;
                if (history > 8) return;
                for (var i = 0; i < history; i++) r.Take(32);
                if (r.Failed) return;

                if (r.Take(1) != 0)
                {
                    r.Bounded(1024);
                    if (r.Take(1) != 0 && inbound) r.Take(8);
                }
                if (r.Failed) return;

                var bunches = new List<Bunch>();
                while (r.Position < r.Length)
                {
                    if (r.Failed) return;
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
                    var seq = reliable ? r.Bounded(1024) : word >> 18;
                    var init = partial && r.Take(1) != 0;
                    var aux = partial && r.Take(1) != 0;
                    var final = partial && r.Take(1) != 0;
                    if (open || reliable) r.Name();
                    var bits = (int)r.Bounded(8192);
                    var payload = r.Blob(bits);
                    if (r.Failed) return;
                    if (channel == profile.Channel)
                        bunches.Add(new Bunch(payload, bits, seq, reliable, exports, mustMap, open, partial, init, final, aux));
                }

                var slot = inbound ? 1 : 0;
                foreach (var b in bunches)
                {
                    if (b.Rel)
                    {
                        var seen = _seenReliable[slot];
                        if (seen.Contains(b.Seq)) continue;
                        if (seen.Count >= 256) seen.RemoveAt(0);
                        seen.Add(b.Seq);
                    }

                    if (!b.Partial)
                    {
                        if (!b.Exp && b.Bits > 0)
                            ReadMessage(b.Data, b.Bits, b.Mmap, b.Open, inbound, profile, onField);
                        continue;
                    }

                    if (b.Init)
                        _pending[slot] = new Pending { Bits = 0, Seq = b.Seq, Reliable = b.Rel, Open = b.Open, MustMap = b.Mmap };
                    var pend = _pending[slot];
                    if (pend == null) continue;
                    if (!b.Init)
                    {
                        var mod = b.Rel ? SeqModReliable : SeqModUnreliable;
                        var delta = (b.Seq + mod - pend.Seq) % mod;
                        if (pend.Reliable != b.Rel || (delta != 1 && (b.Rel || delta != 0)))
                        {
                            _pending[slot] = null;
                            continue;
                        }
                    }
                    if (!b.Exp)
                    {
                        if (!b.Final && !b.Aux && b.Bits % 8 != 0) { _pending[slot] = null; continue; }
                        if (pend.Bits + b.Bits > MaxContentBits) { _pending[slot] = null; continue; }
                        Append(ref pend.Data, pend.Bits, b.Data, b.Bits);
                        pend.Bits += b.Bits;
                    }
                    pend.Seq = b.Seq;
                    if (b.Final)
                    {
                        _pending[slot] = null;
                        if (pend.Bits > 0)
                            ReadMessage(pend.Data, pend.Bits, pend.MustMap, pend.Open, inbound, profile, onField);
                    }
                }
            }

            private static void Append(ref byte[] dst, int offset, ReadOnlySpan<byte> src, int bits)
            {
                Array.Resize(ref dst, (offset + bits + 7) / 8);
                for (var i = 0; i < bits; i++)
                    dst[(offset + i) >> 3] |= (byte)(((src[i >> 3] >> (i & 7)) & 1) << ((offset + i) & 7));
            }

            private sealed class Bunch
            {
                public byte[] Data; public int Bits; public uint Seq;
                public bool Rel, Exp, Mmap, Open, Partial, Init, Final, Aux;
                public Bunch(byte[] data, int bits, uint seq, bool rel, bool exp, bool mmap, bool open,
                             bool partial, bool init, bool final, bool aux)
                {
                    Data = data; Bits = bits; Seq = seq; Rel = rel; Exp = exp; Mmap = mmap;
                    Open = open; Partial = partial; Init = init; Final = final; Aux = aux;
                }
            }
        }

        private static void ReadMessage(
            ReadOnlySpan<byte> data, int bits, bool mustMap, bool open, bool inbound,
            WireProfile profile, Action<int, byte[], int, bool> onField)
        {
            var r = new BitReader(data, bits);
            if (r.Failed) return;
            if (mustMap)
            {
                if (!inbound) return;
                var n = (int)r.Take(16);
                if (r.Failed || n > 1024) return;
                for (var i = 0; i < n && !r.Failed; i++) r.Packed64();
                if (r.Failed) return;
            }
            if (open)
            {
                var guid = r.NetObject();
                if (r.Failed) return;
                if (guid != 0 && (guid & 1) == 0)
                {
                    r.NetObject(); r.NetObject(); r.SpawnVector();
                    if (r.Take(1) != 0) for (var i = 0; i < 3; i++) if (r.Take(1) != 0) r.Take(16);
                    r.SpawnVector(); r.SpawnVector();
                }
                if (r.Failed) return;
            }
            while (r.Position < r.Length)
            {
                if (r.Failed) return;
                var layout = r.Take(1) != 0;
                var actor = r.Take(1) != 0;
                var deleted = false;
                if (!actor)
                {
                    r.NetObject();
                    if (inbound && r.Take(1) == 0)
                    {
                        deleted = r.Take(1) != 0;
                        if (deleted) r.Take(8);
                        else { deleted = r.NetObject() == 0; if (!deleted && r.Take(1) == 0) r.NetObject(); }
                    }
                }
                if (r.Failed) return;
                var count = deleted ? 0 : (int)r.Packed();
                if (r.Failed) return;
                var payload = r.Blob(count);
                if (r.Failed) return;
                if (!actor || layout || deleted) continue;
                var f = new BitReader(payload, count);
                while (f.Position < f.Length)
                {
                    if (f.Failed) break;
                    var index = (int)f.Bounded(profile.FieldUpper);
                    var rawBits = (int)f.Packed();
                    if (f.Failed) break;
                    var raw = f.Blob(rawBits);
                    if (f.Failed) break;
                    onField(index, raw, rawBits, inbound);
                }
            }
        }

        /// <summary>读一个字段的 w 位有符号整数（LSB-first）。</summary>
        private static int ReadAxis(ReadOnlySpan<byte> raw, int bitStart, int w)
        {
            uint v = 0;
            for (var i = 0; i < w; i++)
                v |= (uint)((raw[(bitStart + i) >> 3] >> ((bitStart + i) & 7)) & 1) << i;
            if (w < 32 && (v & (1u << (w - 1))) != 0) v -= 1u << w;
            return unchecked((int)v);
        }

        /// <summary>field 87 → (X,Y,Z)。usedBits 必须来自字段的真实位数。</summary>
        internal static bool TryDecodeCoordinate(ReadOnlySpan<byte> raw, int usedBits, out WorldPoint point)
        {
            point = default;
            var d = usedBits - 41;
            if (d < 0 || d % 3 != 0) return false;
            var w = d / 3;
            if (w < 8 || w > 24) return false;
            var needBits = 8 + 3 * w;
            if (usedBits < needBits || raw.Length * 8 < needBits) return false;
            var x = ReadAxis(raw, 8, w);
            var y = ReadAxis(raw, 8 + w, w);
            var z = ReadAxis(raw, 8 + 2 * w, w);
            point = new WorldPoint(x, y, z, usedBits, w);
            return true;
        }
    }
}
