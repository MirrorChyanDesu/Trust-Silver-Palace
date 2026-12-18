using SharpPcap;
using SharpPcap.LibPcap;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrustSP.Services.Position
{
    /// <summary>UDP payload 回调（自定义委托避免 ref struct 泛型限制）。</summary>
    internal delegate void UdpPayloadHandler(ReadOnlySpan<byte> payload, ushort srcPort, ushort dstPort);

    /// <summary>独立抓包源（不复用 DPS 句柄）：链路层解析 → IPv4 分片重组 → UDP payload 回调。</summary>
    internal sealed class PositionCaptureSource : IDisposable
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, IpFrag> _frags = new();
        private readonly List<LibPcapLiveDevice> _devices = new();
        private UdpPayloadHandler? _onUdp;
        private bool _disposed;

        public void Start(string? deviceName, UdpPayloadHandler onUdp)
        {
            _onUdp = onUdp;
            var list = LibPcapLiveDeviceList.Instance;
            LibPcapLiveDevice dev;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                dev = list.FirstOrDefault(d => d.Name == deviceName)
                      ?? throw new InvalidOperationException($"未找到抓包网卡：{deviceName}");
            }
            else
            {
                dev = list.FirstOrDefault(d => d.Addresses.Any(a =>
                    a.Addr?.ipAddress is IPAddress ip &&
                    ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)))
                      ?? throw new InvalidOperationException("没有可用抓包网卡，请确认已安装 Npcap。");
            }
            dev.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
            _devices.Add(dev);
            dev.Filter = "udp";
            dev.OnPacketArrival += OnPacketArrival;
            dev.StartCapture();
            DeviceName = dev.Name;
        }

        public string? DeviceName { get; private set; }

        public void Stop()
        {
            foreach (var d in _devices)
            {
                try { d.OnPacketArrival -= OnPacketArrival; d.StopCapture(); d.Close(); }
                catch { /* 关闭异常可忽略 */ }
            }
            _devices.Clear();
            lock (_lock) _frags.Clear();
        }

        private void OnPacketArrival(object sender, PacketCapture e)
        {
            try
            {
                var data = e.GetPacket().Data;
                var link = RawLinkOffset(e.GetPacket().LinkLayerType);
                if (link < 0) return;
                var ip = ParseLinkToIp(data, link);
                if (ip < 0) return;
                if ((data[ip] >> 4) == 4 && IsFragmented(data, ip))
                {
                    var full = TryDefragment(data, ip);
                    if (full == null) return;
                    data = full; ip = 0;
                    if ((data[ip] >> 4) != 4) return;
                }
                if ((data[ip] >> 4) != 4) return; // 只处理 IPv4
                var ihl = (data[ip] & 0x0F) * 4;
                if (ihl < 20 || data.Length < ip + ihl + 8 || data[ip + 9] != 17) return;
                var l4 = ip + ihl;
                var udpLen = (data[l4 + 4] << 8) | data[l4 + 5];
                if (udpLen < 8) return;
                var end = Math.Min(l4 + udpLen, data.Length);
                var payload = data.AsSpan(l4 + 8, end - l4 - 8);
                if (payload.IsEmpty) return;
                var sp = (ushort)((data[l4] << 8) | data[l4 + 1]);
                var dp = (ushort)((data[l4 + 2] << 8) | data[l4 + 3]);
                _onUdp?.Invoke(payload, sp, dp);
            }
            catch { /* 无关 UDP 静默 */ }
        }

        private static int RawLinkOffset(PacketDotNet.LinkLayers t) => (int)t switch
        {
            1 => 14, 0 => 4, 114 => 4, 101 => 0,
            12 => 0, 113 => 16, 276 => 20, _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int link)
        {
            if (link != 14) return link;
            if (data.Length < 14) return -1;
            var etherType = (data[12] << 8) | data[13];
            var off = 14;
            while (etherType is 0x8100 or 0x88A8 or 0x9100)
            {
                if (data.Length < off + 4) return -1;
                etherType = (data[off + 2] << 8) | data[off + 3];
                off += 4;
            }
            return etherType == 0x0800 ? off : -1;
        }

        private static bool IsFragmented(byte[] data, int ip)
        {
            if (data.Length < ip + 8) return false;
            return (((data[ip + 6] << 8) | data[ip + 7]) & 0x3FFF) != 0;
        }

        private byte[]? TryDefragment(byte[] data, int ip)
        {
            var ihl = (data[ip] & 0x0F) * 4;
            var total = (data[ip + 2] << 8) | data[ip + 3];
            var id = (data[ip + 4] << 8) | data[ip + 5];
            var ff = (data[ip + 6] << 8) | data[ip + 7];
            var more = (ff & 0x2000) != 0;
            var fragOff = (ff & 0x1FFF) * 8;
            var proto = data[ip + 9];
            var src = $"{data[ip + 12]}.{data[ip + 13]}.{data[ip + 14]}.{data[ip + 15]}";
            var dst = $"{data[ip + 16]}.{data[ip + 17]}.{data[ip + 18]}.{data[ip + 19]}";
            var key = $"{src}|{dst}|{id}|{proto}";
            var copyLen = Math.Min(total, data.Length) - ip - ihl;
            if (copyLen <= 0) return null;
            var frag = new byte[copyLen];
            Array.Copy(data, ip + ihl, frag, 0, copyLen);

            lock (_lock)
            {
                var now = Environment.TickCount64;
                if (_frags.Count > 256)
                    foreach (var k in _frags.Where(kv => now - kv.Value.First > 15_000).Select(kv => kv.Key).ToList())
                        _frags.Remove(k);
                if (!_frags.TryGetValue(key, out var e) || now - e.First > 15_000)
                {
                    e = new IpFrag { First = now };
                    _frags[key] = e;
                }
                if (e.Parts.Count > 64) return null;
                if (fragOff == 0)
                {
                    e.Header = new byte[ihl];
                    Array.Copy(data, ip, e.Header, 0, ihl);
                }
                if (!more && fragOff > 0) e.Total = fragOff + frag.Length;
                if (!e.Parts.Any(p => p.Off == fragOff)) e.Parts.Add((fragOff, frag));
                if (e.Total < 0 || e.Header == null) return null;
                e.Parts.Sort((a, b) => a.Off - b.Off);
                var cursor = 0;
                foreach (var p in e.Parts)
                {
                    if (p.Off > cursor) return null;
                    if (p.Off + p.Data.Length > cursor) cursor = p.Off + p.Data.Length;
                }
                if (cursor < e.Total) return null;
                var full = new byte[e.Total];
                Array.Copy(e.Header, 0, full, 0, e.Header.Length);
                foreach (var p in e.Parts)
                {
                    if (p.Off >= e.Total) continue;
                    Array.Copy(p.Data, 0, full, p.Off, Math.Min(p.Data.Length, e.Total - p.Off));
                }
                _frags.Remove(key);
                return full;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();
            _disposed = true;
        }

        private sealed class IpFrag
        {
            public long First;
            public byte[]? Header;
            public int Total = -1;
            public List<(int Off, byte[] Data)> Parts = new();
        }
    }
}
