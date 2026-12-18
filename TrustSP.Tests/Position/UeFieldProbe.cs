using System;
using System.Collections.Generic;
using System.Text;

namespace TrustSP.Tests.Position
{
    /// <summary>
    /// 精简 UE 复制流字段探针（复刻 UDP/probe_xy.py 的 BitReader/datagram/message，
    /// 该逻辑已在 19 份 pcapng 上提取 f18 全量 333 帧并核对）。
    /// 用途：回放工具提取 inbound field18 世界组签名，不依赖主项目 internal 解码器，
    /// 避免一期为回放改动主项目 Transport 现有行为。只读、不改任何状态。
    /// </summary>
    internal sealed class UeFieldProbe
    {
        private readonly byte _prefix;
        private readonly uint _channel;
        private readonly uint _fieldUpper;
        private readonly Dictionary<int, Dictionary<uint, int>> _seen = new();

        public UeFieldProbe(byte prefix, uint channel = 3, uint fieldUpper = 219)
        {
            _prefix = prefix; _channel = channel; _fieldUpper = fieldUpper;
        }

        private sealed class Bits
        {
            private readonly byte[] _d;
            public int P;
            public readonly int N;
            public Bits(byte[] data, int n) { _d = data; N = n; }
            public ulong Take(int k)
            {
                if (k < 0 || k > 64 || P + k > N) throw new InvalidOperationException("bit overflow");
                ulong v = 0;
                for (var i = 0; i < k; i++) v |= (ulong)((_d[(P + i) >> 3] >> ((P + i) & 7)) & 1) << i;
                P += k;
                return v;
            }
            public uint Packed()
            {
                uint v = 0;
                for (var i = 0; i < 5; i++)
                {
                    var b = (byte)Take(8);
                    v |= (uint)(b >> 1) << (7 * i);
                    if ((b & 1) == 0) return v;
                }
                throw new InvalidOperationException("packed unterminated");
            }
            public ulong Packed64()
            {
                ulong v = 0;
                for (var i = 0; i < 10; i++)
                {
                    var b = Take(8);
                    v |= (b >> 1) << (i * 7);
                    if ((b & 1) == 0) return v;
                }
                throw new InvalidOperationException("packed64 unterminated");
            }
            public uint Bounded(uint mx)
            {
                uint v = 0, mask = 1;
                while (v + mask < mx) { v |= (uint)Take(1) * mask; mask <<= 1; }
                return v;
            }
            public byte[] Blob(int k)
            {
                if (k < 0 || P + k > N) throw new InvalidOperationException("blob overflow");
                var outb = new byte[(k + 7) / 8];
                for (var i = 0; i < outb.Length; i++)
                {
                    var bb = 0;
                    for (var j = 0; j < Math.Min(k - i * 8, 8); j++) bb |= (int)Take(1) << j;
                    outb[i] = (byte)bb;
                }
                return outb;
            }
            public void Name()
            {
                if (Take(1) == 1) { Packed(); return; } // hardcoded: 跟一个 packed
                var raw = Take(32);
                var n = (raw & 0x80000000) != 0 ? (long)raw - (1L << 32) : (long)raw;
                var cnt = (int)Math.Abs(n);
                if (cnt > 4096) throw new InvalidOperationException("name too long");
                if (n < 0) for (var i = 0; i < cnt; i++) Take(16);
                else Blob(cnt * 8);
                Take(32);
            }
            private void NetObj(int depth = 0)
            {
                if (depth > 16) throw new InvalidOperationException("netobj deep");
                var guid = Packed64();
                if (guid == 1)
                {
                    var flags = (byte)Take(8);
                    if ((flags & 1) != 0) { NetObj(depth + 1); String(); if ((flags & 4) != 0) Take(32); }
                }
            }
            private void String()
            {
                var raw = Take(32);
                var n = (raw & 0x80000000) != 0 ? (long)raw - (1L << 32) : (long)raw;
                var cnt = (int)Math.Abs(n);
                if (cnt > 4096) throw new InvalidOperationException("string too long");
                if (n < 0) for (var i = 0; i < cnt; i++) Take(16);
                else Blob(cnt * 8);
            }
            private void SpawnVector()
            {
                if (Take(1) == 0) return;
                if (Take(1) == 0) { Take(64); Take(64); Take(64); return; }
                var header = Bounded(128);
                var width = (int)(header & 63);
                if (width == 0) width = (header & 64) != 0 ? 64 : 32;
                Take(width); Take(width); Take(width);
            }
            public void SkipOpen()
            {
                var guid = Packed64();
                if (guid != 0 && (guid & 1) == 0)
                {
                    NetObj(); NetObj(); SpawnVector();
                    if (Take(1) != 0) for (var i = 0; i < 3; i++) if (Take(1) != 0) Take(16);
                    SpawnVector(); SpawnVector();
                }
            }
        }

        private static int Termination(byte[] d)
        {
            if (d.Length == 0) return -1;
            var last = d[^1];
            if (last == 0) return -1;
            var lz = System.Numerics.BitOperations.LeadingZeroCount((uint)last) - 24;
            return (d.Length - 1) * 8 + 7 - lz;
        }

        private sealed class Bunch
        {
            public byte[] Data = Array.Empty<byte>();
            public int Bits, Seq;
            public bool Rel, Exp, Mmap, Open, Partial, Init, Final, Aux;
        }

        /// <summary>解一个 UDP payload，回调每个 field 的 (index, raw, usedBits)。</summary>
        public void Datagram(byte[] data, bool inbound, Action<int, byte[], int> onField)
        {
            var outerLen = Termination(data);
            if (outerLen < 6) return;
            var o = new Bits(data, outerLen);
            if ((int)o.Take(6) != _prefix) return;
            var inter = o.Blob(outerLen - 6);
            var innerLen = Termination(inter);
            var r = new Bits(inter, innerLen);
            var word = (uint)r.Take(32);
            var history = (int)(word & 15) + 1;
            if (history > 8) return;
            for (var i = 0; i < history; i++) r.Take(32);
            if (r.Take(1) != 0)
            {
                r.Bounded(1024);
                if (r.Take(1) != 0 && inbound) r.Take(8);
            }
            var bunches = new List<Bunch>();
            while (r.P < r.N)
            {
                var control = r.Take(1) != 0;
                var op = control && r.Take(1) != 0;
                var cl = control && r.Take(1) != 0;
                if (cl) r.Bounded(15);
                r.Take(1);
                var reliable = r.Take(1) != 0;
                var channel = r.Packed();
                var exports = r.Take(1) != 0;
                var mustmap = r.Take(1) != 0;
                var partial = r.Take(1) != 0;
                var seq = reliable ? (int)r.Bounded(1024) : (int)(word >> 18);
                var init = partial && r.Take(1) != 0;
                var aux = partial && r.Take(1) != 0;
                var final = partial && r.Take(1) != 0;
                if (op || reliable) r.Name();
                var bits = (int)r.Bounded(8192);
                var payload = r.Blob(bits);
                if (channel == _channel)
                    bunches.Add(new Bunch { Data = payload, Bits = bits, Seq = seq, Rel = reliable, Exp = exports,
                        Mmap = mustmap, Open = op, Partial = partial, Init = init, Final = final, Aux = aux });
            }
            var slot = inbound ? 1 : 0;
            if (!_seen.TryGetValue(slot, out var seen)) { seen = new Dictionary<uint, int>(); _seen[slot] = seen; }
            foreach (var b in bunches)
            {
                if (b.Rel)
                {
                    seen.TryGetValue((uint)b.Seq, out var c);
                    if (c > 0) continue;
                    seen[(uint)b.Seq] = 1;
                }
                if (!b.Partial)
                {
                    if (!b.Exp && b.Bits > 0) Message(b.Data, b.Bits, b.Mmap, b.Open, inbound, onField);
                    continue;
                }
                // 分片重组（回放工具只关心 f18，简化为按 seq 累积）
                if (b.Init) { _pending[slot] = new Bunch { Data = Array.Empty<byte>(), Bits = 0, Seq = b.Seq, Open = b.Open, Mmap = b.Mmap }; }
                var pend = _pending[slot];
                if (pend == null) continue;
                if (!b.Init)
                {
                    var delta = (b.Seq + 1024 - pend.Seq) % 1024;
                    if (pend.Rel != b.Rel || (delta != 1 && (b.Rel || delta != 0))) { _pending[slot] = null; continue; }
                }
                if (!b.Exp)
                {
                    var merged = new byte[pend.Data.Length + b.Data.Length];
                    Buffer.BlockCopy(pend.Data, 0, merged, 0, pend.Data.Length);
                    Buffer.BlockCopy(b.Data, 0, merged, pend.Data.Length, b.Data.Length);
                    pend.Data = merged; pend.Bits += b.Bits;
                }
                pend.Seq = b.Seq;
                if (b.Final)
                {
                    _pending[slot] = null;
                    if (pend.Bits > 0) Message(pend.Data, pend.Bits, pend.Mmap, pend.Open, inbound, onField);
                }
            }
        }

        private readonly Bunch?[] _pending = new Bunch?[2];

        private void Message(byte[] data, int bits, bool mustMap, bool open, bool inbound, Action<int, byte[], int> onField)
        {
            var r = new Bits(data, bits);
            if (mustMap)
            {
                if (!inbound) return;
                var n = (int)r.Take(16);
                for (var i = 0; i < n; i++) r.Packed64();
            }
            if (open) r.SkipOpen();
            while (r.P < r.N)
            {
                var layout = r.Take(1) != 0;
                var actor = r.Take(1) != 0;
                var deleted = false;
                if (!actor)
                {
                    // netobj inline
                    var guid = r.Packed64();
                    if (guid == 1)
                    {
                        var flags = (byte)r.Take(8);
                        if ((flags & 1) != 0)
                        {
                            // 递归 netobj + string（简化：内联单层，与 Python 一致）
                            r.Packed64();
                            var raw2 = r.Take(32);
                            var n2 = (raw2 & 0x80000000) != 0 ? (long)raw2 - (1L << 32) : (long)raw2;
                            var cnt2 = (int)Math.Abs(n2);
                            if (n2 < 0) for (var i = 0; i < cnt2; i++) r.Take(16);
                            else r.Blob(cnt2 * 8);
                            if ((flags & 4) != 0) r.Take(32);
                        }
                    }
                    if (inbound && r.Take(1) == 0)
                    {
                        deleted = r.Take(1) != 0;
                        if (deleted) r.Take(8);
                        else
                        {
                            deleted = r.Packed64() == 0;
                            if (!deleted && r.Take(1) == 0) r.Packed64();
                        }
                    }
                }
                var count = deleted ? 0 : (int)r.Packed();
                var payload = r.Blob(count);
                if (!actor || layout || deleted) continue;
                var f = new Bits(payload, count);
                while (f.P < f.N)
                {
                    var index = (int)f.Bounded(_fieldUpper);
                    var rawBits = (int)f.Packed();
                    var raw = f.Blob(rawBits);
                    onField(index, raw, rawBits);
                }
            }
        }
    }
}
