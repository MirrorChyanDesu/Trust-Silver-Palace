using System;
using System.Text;
using System.Threading;
using TrustSP.Services.Interfaces;

namespace TrustSP.Helpers.Utils
{
    /// <summary>
    /// 抓包日志唯一出口。将来要改成独立文件 / 本地 API / 遮罩，只改这一个文件。
    /// </summary>
    public static class PacketTrace
    {
        private static long _seq;

        /// <summary>收包：方向 + 协议 + 长度 + 摘要。</summary>
        public static void Rx(ILogService log, string proto, int length, string summary)
            => log.LogTrace($"[抓包] RX #{Next()} {proto} len={length} {summary}");

        /// <summary>收包折叠汇总：一个限流窗口一条，含包数与总字节，避免逐包刷屏。</summary>
        public static void RxFolded(ILogService log, string proto, int packets, long bytes, string summary)
            => log.LogTrace($"[抓包] RX #{Next()} {proto} ×{packets}包 {bytes}B {summary}");

        /// <summary>发包。</summary>
        public static void Tx(ILogService log, string proto, int length, string summary)
            => log.LogTrace($"[抓包] TX #{Next()} {proto} len={length} {summary}");

        /// <summary>HEX dump：默认只打前 64 字节，避免一行刷爆 20MB 滚动窗口。</summary>
        public static void Hex(ILogService log, string tag, ReadOnlySpan<byte> data, int maxBytes = 64)
        {
            int n = Math.Min(data.Length, maxBytes);
            var sb = new StringBuilder(n * 3 + 32);
            sb.Append("[抓包] HEX ").Append(tag).Append(" (").Append(data.Length).Append("B) ");
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(i % 16 == 0 ? " | " : " ");
                sb.Append(data[i].ToString("X2"));
            }
            if (data.Length > n) sb.Append(" …");
            log.LogTrace(sb.ToString());
        }

        private static long Next() => Interlocked.Increment(ref _seq);
    }
}
