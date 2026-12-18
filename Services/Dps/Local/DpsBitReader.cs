using System.Text;

namespace TrustSP.Services.Dps.Local
{
    /// <summary>
    /// LSB-first 位流读取原语。UE 复制流的位从低地址字节的低位开始排布，
    /// 与常规 MSB-first（如 IP 头）相反，必须逐位组装，不能按字节误解。
    ///
    /// 静默模式（soft=true）专供 LocalV2 抓包引擎：校验失败只置 Failed 标志，
    /// 不 throw。VS 第一机会异常逐条打印会把抓包线程拖慢数秒；不抛异常后
    /// 既没有输出窗口刷屏，延迟也一起消失。非静默调用方行为完全不变。
    /// </summary>
    internal ref struct DpsBitReader
    {
        private const int MaxItems = 1024;
        private const int MaxRpcBits = 8 * 1024 * 1024;
        private const int MaxStringChars = 4096;

        private readonly ReadOnlySpan<byte> _data;
        private readonly bool _soft;
        /// <summary>静默模式下是否有校验失败；调用方必须在此为 true 时立即早退。</summary>
        public bool Failed { get; private set; }
        public int Position { get; private set; }
        public int Length { get; }

        public DpsBitReader(ReadOnlySpan<byte> data, int bitLength, bool soft = false)
        {
            _data = data;
            _soft = soft;
            Failed = false;
            Position = 0;
            Length = bitLength;
            if (bitLength < 0 || bitLength > MaxRpcBits)
            {
                Fail("BUDGET_EXCEEDED", $"RPC 位数 {bitLength} 超出预算。");
                return;
            }
            if (bitLength > data.Length * 8)
            {
                Fail("TRUNCATED", "声明位数超过缓冲区容量。");
            }
        }

        /// <summary>供解码器在自身校验失败（如递归过深）时联动置位。</summary>
        public void MarkFailed() => Failed = true;

        /// <summary>唯一的失败出口：静默模式只记录，非静默模式保持原有异常。</summary>
        private void Fail(string domain, string message)
        {
            if (_soft) { Failed = true; return; }
            throw new DpsWireException(domain, message);
        }

        /// <summary>取 n 个低位在前的位，组装成整数（n ≤ 64）。</summary>
        public ulong Take(int n)
        {
            if (n < 0 || n > 64 || n > Length - Position)
            {
                Fail("TRUNCATED", $"读取 {n} 位越界（剩余 {Length - Position}）。");
                return 0;
            }
            ulong value = 0;
            for (var i = 0; i < n; i++)
            {
                var bit = Position + i;
                value |= (ulong)((_data[bit >> 3] >> (bit & 7)) & 1) << i;
            }
            Position += n;
            return value;
        }

        public byte[] Bytes(int n)
        {
            if (n < 0 || n > (Length - Position) / 8)
            {
                Fail("TRUNCATED", $"读取 {n} 字节越界。");
                return Array.Empty<byte>();
            }
            var result = new byte[n];
            for (var i = 0; i < n; i++)
            {
                result[i] = (byte)Take(8);
                if (Failed) return Array.Empty<byte>();
            }
            return result;
        }

        /// <summary>读数组长度；同时校验元素上限与最小位预算，防畸形包 OOM。</summary>
        public int Count(int bits, int minBitsPerItem)
        {
            var count = (int)Take(bits);
            if (Failed) return 0;
            if (count < 0 || count > MaxItems)
            {
                Fail("BUDGET_EXCEEDED", $"数组长度 {count} 超出上限。");
                return 0;
            }
            if ((long)count * minBitsPerItem > Length - Position)
            {
                Fail("TRUNCATED", "数组内容超出剩余位。");
                return 0;
            }
            return count;
        }

        public bool Boolean()
        {
            var v = Take(32);
            if (Failed) return false;
            return v switch
            {
                0 => false,
                1 => true,
                _ => FailBool()
            };
        }

        private bool FailBool()
        {
            Fail("INVALID_VALUE", "布尔位不是 0/1。");
            return false;
        }

        /// <summary>读取"字段存在"标记：必须是 1，否则该 wire 分支不支持。</summary>
        public void Present()
        {
            if (Take(1) == 0) Fail("UNSUPPORTED", "字段存在标记为 0。");
        }

        /// <summary>读 UE 字符串：正数=ASCII，负数=UTF16，末尾含终止 0。</summary>
        public string String()
        {
            var n = (int)Take(32);
            if (Failed) return string.Empty;
            if (n == 0) return string.Empty;
            var count = Math.Abs(n);
            if (count > MaxStringChars)
            {
                Fail("BUDGET_EXCEEDED", $"字符串长度 {count} 超出上限。");
                return string.Empty;
            }

            if (n < 0)
            {
                var chars = new char[count];
                for (var i = 0; i < count; i++)
                {
                    chars[i] = (char)Take(16);
                    if (Failed) return string.Empty;
                }
                if (chars[^1] != '\0')
                {
                    Fail("INVALID_VALUE", "UTF16 字符串缺少终止符。");
                    return string.Empty;
                }
                return new string(chars, 0, count - 1);
            }

            var bytes = Bytes(count);
            if (Failed) return string.Empty;
            if (bytes[^1] != 0 || bytes.Any(b => b > 0x7F))
            {
                Fail("UNSUPPORTED", "ASCII 字符串不合法。");
                return string.Empty;
            }
            return Encoding.ASCII.GetString(bytes, 0, count - 1);
        }

        /// <summary>读 5 字节打包 varint（每字节低位为续位标记）。</summary>
        public uint Packed()
        {
            uint value = 0;
            for (var i = 0; i < 5; i++)
            {
                var b = (byte)Take(8);
                if (Failed) return 0;
                if (i == 4 && (b >> 1) > 15)
                {
                    Fail("INVALID_VALUE", "packed 末字节越界。");
                    return 0;
                }
                value |= (uint)(b >> 1) << (7 * i);
                if ((b & 1) == 0) return value;
            }
            Fail("INVALID_VALUE", "packed varint 未终止。");
            return 0;
        }

        /// <summary>读 10 字节打包 varint（net guid 用）。</summary>
        public ulong Packed64()
        {
            ulong value = 0;
            for (var i = 0; i < 10; i++)
            {
                var b = Take(8);
                if (Failed) return 0;
                if (i == 9 && (b >> 1) > 1)
                {
                    Fail("INVALID_VALUE", "packed64 末字节越界。");
                    return 0;
                }
                value |= (b >> 1) << (i * 7);
                if ((b & 1) == 0) return value;
            }
            Fail("INVALID_VALUE", "packed64 varint 未终止。");
            return 0;
        }

        /// <summary>读 FName：hardcoded（packed）或 text（string + number）。</summary>
        public DpsName Name()
        {
            var hardcoded = Take(1);
            if (Failed) return null!;
            if (hardcoded == 1)
            {
                var id = Packed();
                return Failed ? null! : DpsName.FromHardcoded(id);
            }
            var text = String();
            if (Failed) return null!;
            var number = (uint)Take(32);
            return Failed ? null! : DpsName.FromText(text, number);
        }

        /// <summary>读 actor 引用：flags 决定是 name 还是 7 个固定字段，可选第 8 字段。</summary>
        public DpsActorRef Actor()
        {
            var flags = (byte)Take(3);
            if (Failed) return null!;
            DpsName? name = null;
            var fields = new List<(int Offset, uint Value)>();
            if ((flags & 1) != 0)
            {
                name = Name();
                if (Failed) return null!;
            }
            else
            {
                foreach (var offset in new[] { 0, 4, 8, 12, 20, 24, 16 })
                {
                    fields.Add((offset, (uint)Take(32)));
                    if (Failed) return null!;
                }
            }
            if ((flags & 2) != 0)
            {
                fields.Add((36, (uint)Take(32)));
                if (Failed) return null!;
            }
            fields.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            return new DpsActorRef(flags, name!, fields.ToArray());
        }

        /// <summary>读有界小整数（UE 的序列化范围编码）。</summary>
        public uint Bounded(uint max)
        {
            uint value = 0, mask = 1;
            while (value + mask < max)
            {
                value |= (uint)Take(1) * mask;
                if (Failed) return 0;
                mask <<= 1;
            }
            return value;
        }

        /// <summary>读 n 位长度的字节块（按位打包，末尾补零）。</summary>
        public byte[] Blob(int n)
        {
            if (n < 0 || n > Length - Position)
            {
                Fail("TRUNCATED", $"blob {n} 位越界。");
                return Array.Empty<byte>();
            }
            var data = new byte[(n + 7) / 8];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)Take(Math.Min(n - i * 8, 8));
                if (Failed) return Array.Empty<byte>();
            }
            return data;
        }

        public void Finish()
        {
            if (Position != Length) Fail("TRAILING_BITS", $"RPC 尾部剩余 {Length - Position} 位未消费。");
        }
    }
}
