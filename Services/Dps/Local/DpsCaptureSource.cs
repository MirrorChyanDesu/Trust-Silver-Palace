using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SharpPcap;
using SharpPcap.LibPcap;
using TrustSP.Helpers.Utils;
using TrustSP.Models.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dps.Local
{
    /// <summary>UDP payload 回调；用自定义委托传递 Span，避免泛型委托的 ref struct 限制。</summary>
    internal delegate void UdpPayloadHandler(
        ReadOnlySpan<byte> payload, string srcIp, string dstIp,
        ushort srcPort, ushort dstPort, bool inbound);

    /// <summary>
    /// DPS 抓包源：基于 SharpPcap 抓取游戏进程的 UDP 流量。
    /// 链路层解析与 IPv4 分片重组沿用抽卡模块的成熟算法（DPS 只需 UDP，无 TCP 流重组）。
    /// </summary>
    internal sealed class DpsCaptureSource : IDisposable
    {
        private readonly ILogService _log;
        private readonly object _flowLock = new();
        private readonly Dictionary<string, IpFrag> _ipFrags = new();
        private readonly List<LibPcapLiveDevice> _openDevices = new();
        private UdpPayloadHandler? _onUdpPayload;
        private long _captured;
        private long _packetErrors;
        private string? _firstPacketError;
        // 抓包 TRACE 仅统计"游戏 UDP 相关"包，避免整张网卡的无关 UDP 把日志冲爆。
        private long _traceGameUdp;
        private bool _disposed;

        public DpsCaptureSource(ILogService log)
        {
            _log = log;
        }

        public long Captured => Interlocked.Read(ref _captured);
        public long PacketErrors => Interlocked.Read(ref _packetErrors);
        public string? FirstPacketError => Volatile.Read(ref _firstPacketError);

        /// <summary>探测游戏进程与网卡，返回与 DpsCaptureDetectResult 对齐的结果。</summary>
        public DpsCaptureDetectResult Detect()
        {
            var result = new DpsCaptureDetectResult();
            var devices = SafeListDevices();
            foreach (var dev in devices)
            {
                var info = new DpsCaptureDetectResult.DeviceInfo
                {
                    Name = dev.Name,
                    Description = string.IsNullOrWhiteSpace(dev.Description) ? dev.Name : dev.Description
                };
                foreach (var addr in dev.Addresses)
                {
                    if (addr.Addr?.ipAddress is IPAddress ip && ip.AddressFamily == AddressFamily.InterNetwork)
                        info.Ipv4.Add(ip.ToString());
                }
                result.Devices.Add(info);
            }

            var gameProc = Process.GetProcessesByName(
                Path.GetFileNameWithoutExtension(Helpers.GameConstants.GameExe)).FirstOrDefault();
            result.GameProcessDetected = gameProc is not null;

            var localIps = gameProc is null ? Array.Empty<IPAddress>() : GetProcessLocalIps(gameProc.Id);
            result.LocalIpDetected = localIps.Count > 0;

            if (localIps.Count > 0)
            {
                var match = result.Devices.FirstOrDefault(d =>
                    d.Ipv4.Any(ipStr => localIps.Any(ip => ip.ToString() == ipStr)));
                result.RecommendedDevice = match?.Name ?? result.Devices.FirstOrDefault()?.Name;
            }
            else
            {
                result.RecommendedDevice = result.Devices.FirstOrDefault(
                    d => d.Ipv4.Count > 0 && d.Ipv4.All(ip => ip != "127.0.0.1"))?.Name
                    ?? result.Devices.FirstOrDefault()?.Name;
            }
            return result;
        }

        public void Start(string? deviceName, UdpPayloadHandler onUdpPayload)
        {
            _onUdpPayload = onUdpPayload;
            var devices = SafeListDevices();
            LibPcapLiveDevice? selected;
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                var gameProc = Process.GetProcessesByName(
                    Path.GetFileNameWithoutExtension(Helpers.GameConstants.GameExe)).FirstOrDefault();
                var localIps = gameProc is null ? Array.Empty<IPAddress>() : GetProcessLocalIps(gameProc.Id);
                selected = devices.FirstOrDefault(d =>
                    d.Addresses.Any(a => a.Addr?.ipAddress is IPAddress ip &&
                        localIps.Any(x => x.Equals(ip))))
                    ?? devices.FirstOrDefault(d => d.Addresses.Any(
                        a => a.Addr?.ipAddress is IPAddress ip &&
                             ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)));
            }
            else
            {
                selected = devices.FirstOrDefault(d => d.Name == deviceName);
                if (selected is null)
                    throw new DpsWireException("DEVICE_NOT_FOUND", $"未找到抓包网卡：{deviceName}");
            }
            if (selected is null)
                throw new DpsWireException("NO_DEVICE", "没有可用的抓包网卡。请确认已安装 Npcap。");

            // 即时模式 + 短超时：默认 ReadTimeout=1000ms 会把包攒够 1 秒才交付，
            // 直接造成 DPS 显示延迟。Immediate=true 让每个包到达即上报。
            selected.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
            _openDevices.Add(selected);
            selected.Filter = "udp";
            selected.OnPacketArrival += OnPacketArrival;
            selected.StartCapture();

            // ① 开闸：抓包 TRACE 独立总闸，只在本会话期间生效。
            _log.TraceEnabled = true;
            Interlocked.Exchange(ref _traceGameUdp, 0);
            _log.LogInfo($"[DPS-LOCAL] 抓包已启动：{selected.Name}");
        }

        public void Stop()
        {
            foreach (var dev in _openDevices)
            {
                try
                {
                    dev.OnPacketArrival -= OnPacketArrival;
                    dev.StopCapture();
                    dev.Close();
                }
                catch (Exception ex)
                {
                    _log.LogDebug($"[DPS-LOCAL] 关闭网卡 {dev.Name} 时异常：{ex.Message}");
                }
            }
            _openDevices.Clear();
            lock (_flowLock) _ipFrags.Clear();

            // ③ 关闸：TRACE 只在抓包会话期间输出，停止后不再写文件/推 UI。
            _log.TraceEnabled = false;
            _log.LogInfo($"[DPS-LOCAL] 抓包已停止：TR UDP={Interlocked.Read(ref _traceGameUdp)}");
        }

        private void OnPacketArrival(object sender, PacketCapture e)
        {
            Interlocked.Increment(ref _captured);
            try
            {
                var packet = e.GetPacket();
                var data = packet.Data;
                var link = RawLinkOffset(packet.LinkLayerType);
                if (link < 0) return;
                var ipOffset = ParseLinkToIp(data, link);
                if (ipOffset < 0) return;

                if ((data[ipOffset] >> 4) == 4 && IsFragmented(data, ipOffset))
                {
                    var full = TryDefragment(data, ipOffset);
                    if (full is null) return;
                    data = full;
                    ipOffset = 0;
                }

                ProcessUdp(data, ipOffset);
            }
            catch (Exception ex)
            {
                var n = Interlocked.Increment(ref _packetErrors);
                if (n == 1) Volatile.Write(ref _firstPacketError, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private void ProcessUdp(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 20) return;
            var version = data[ipOffset] >> 4;
            int l4Offset;
            string srcIp, dstIp;
            if (version == 4)
            {
                var ihl = (data[ipOffset] & 0x0F) * 4;
                if (ihl < 20 || data.Length < ipOffset + ihl + 8) return;
                if (data[ipOffset + 9] != 17) return; // UDP only
                l4Offset = ipOffset + ihl;
                srcIp = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}";
                dstIp = $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}";
            }
            else if (version == 6)
            {
                if (data.Length < ipOffset + 48) return;
                var next = data[ipOffset + 6];
                l4Offset = ipOffset + 40;
                // IPv6 扩展头（逐跳/路由/目的选项）：按长度字段跳过。
                while (next is 0 or 43 or 60)
                {
                    if (data.Length < l4Offset + 8) return;
                    next = data[l4Offset];
                    l4Offset += (data[l4Offset + 1] + 1) * 8;
                }
                if (data.Length < l4Offset + 8) return;
                if (next != 17) return;
                srcIp = BitConverter.ToString(data, ipOffset + 8, 16);
                dstIp = BitConverter.ToString(data, ipOffset + 24, 16);
            }
            else return;

            var udpLen = (data[l4Offset + 4] << 8) | data[l4Offset + 5];
            if (udpLen < 8) return;
            var end = Math.Min(l4Offset + udpLen, data.Length);
            var payload = data.AsSpan(l4Offset + 8, end - l4Offset - 8);
            if (payload.IsEmpty) return;

            var srcPort = (ushort)((data[l4Offset] << 8) | data[l4Offset + 1]);
            var dstPort = (ushort)((data[l4Offset + 2] << 8) | data[l4Offset + 3]);
            // inbound 判定：目的 IP 属于本机 → 服务器下发（settlement）；否则出站（request）。
            var inbound = IsLocalAddress(dstIp);

            // ② 抓包 TRACE：整张网卡 UDP 每秒上千包，逐包全打会冲爆日志与 UI。
            // 这里按 1/16 采样记录摘要；真正有价值的请求/结算字段由引擎层单独打 HEX。
            // TraceEnabled 关闭时 LogTrace 第一行即返回，开销可忽略。
            if (_log.TraceEnabled && payload.Length > 0)
            {
                var n = Interlocked.Increment(ref _traceGameUdp);
                if (n % 16 == 1 || n <= 8)
                {
                    var dir = inbound ? "RX" : "TX";
                    var summary = $"{srcIp}:{srcPort}->{dstIp}:{dstPort} p={payload[0] & 0x3F}";
                    if (inbound) PacketTrace.Rx(_log, "DPS", payload.Length, summary);
                    else PacketTrace.Tx(_log, "DPS", payload.Length, summary);
                    // 前 8 个包打 HEX，便于首次标定时确认 wire 格式。
                    if (n <= 8) PacketTrace.Hex(_log, $"DPS-{dir}#{n}", payload, 64);
                }
            }

            _onUdpPayload?.Invoke(payload, srcIp, dstIp, srcPort, dstPort, inbound);
        }

        private static bool IsLocalAddress(string ip)
        {
            if (ip == "127.0.0.1" || ip.StartsWith("FE80", StringComparison.OrdinalIgnoreCase)) return true;
            // IPv6 用 BitConverter.ToString 生成，带横杠，Parse 会抛 FormatException；
            // 无关包每个都抛一次会把 VS 输出窗口刷爆。TryParse 静默失败即可。
            if (!IPAddress.TryParse(ip, out var target)) return false;
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Any(a => a.Address.Equals(target));
            }
            catch { return false; }
        }

        private static IReadOnlyList<IPAddress> GetProcessLocalIps(int pid)
        {
            var result = new List<IPAddress>();
            try
            {
                var props = IPGlobalProperties.GetIPGlobalProperties();
                // .NET 无原生 PID→连接映射，退回按本机所有非回环 IPv4 处理（与抽卡模块一致）。
                var endpoints = props.GetActiveTcpConnections()
                    .Select(c => c.LocalEndPoint)
                    .Concat(props.GetActiveTcpListeners());
                foreach (var ep in endpoints)
                {
                    if (ep.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ep.Address))
                        result.Add(ep.Address);
                }
            }
            catch { }
            return result.Distinct().ToList();
        }

        private static IReadOnlyList<LibPcapLiveDevice> SafeListDevices()
        {
            try { return LibPcapLiveDeviceList.Instance; }
            catch (Exception ex)
            {
                throw new DpsWireException("NPCAP_UNAVAILABLE",
                    $"无法枚举抓包网卡（Npcap 未安装或权限不足）：{ex.Message}");
            }
        }

        private static int RawLinkOffset(PacketDotNet.LinkLayers t) => (int)t switch
        {
            1 => 14, 0 => 4, 114 => 4, 101 => 0,
            12 => 0, 113 => 16, 276 => 20, _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int link)
        {
            if (link == 14)
            {
                if (data.Length < 14) return -1;
                var etherType = (data[12] << 8) | data[13];
                var off = 14;
                while (etherType is 0x8100 or 0x88A8 or 0x9100)
                {
                    if (data.Length < off + 4) return -1;
                    etherType = (data[off + 2] << 8) | data[off + 3];
                    off += 4;
                }
                if (etherType is 0x0800 or 0x86DD) return off;
                if (etherType == 0x8864)
                {
                    if (data.Length < off + 8 || data[off + 1] != 0) return -1;
                    var pppProto = (data[off + 6] << 8) | data[off + 7];
                    return pppProto is 0x0021 or 0x0057 ? off + 8 : -1;
                }
                return -1;
            }
            return link;
        }

        private static bool IsFragmented(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 8) return false;
            var flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            return (flagsFrag & 0x3FFF) != 0;
        }

        private byte[]? TryDefragment(byte[] data, int ipOffset)
        {
            var ihl = (data[ipOffset] & 0x0F) * 4;
            var totalIp = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            var ipId = (data[ipOffset + 4] << 8) | data[ipOffset + 5];
            var flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            var moreFrag = (flagsFrag & 0x2000) != 0;
            var fragOff = (flagsFrag & 0x1FFF) * 8;
            var proto = data[ipOffset + 9];
            var src = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}";
            var dst = $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}";
            var key = $"{src}|{dst}|{ipId}|{proto}";

            var copyLen = Math.Min(totalIp, data.Length) - ipOffset - ihl;
            if (copyLen <= 0) return null;
            var frag = new byte[copyLen];
            Array.Copy(data, ipOffset + ihl, frag, 0, copyLen);

            lock (_flowLock)
            {
                var now = Environment.TickCount64;
                if (_ipFrags.Count > 256)
                    foreach (var k in _ipFrags.Where(kv => now - kv.Value.FirstSeen > 15_000).Select(kv => kv.Key).ToList())
                        _ipFrags.Remove(k);

                if (!_ipFrags.TryGetValue(key, out var entry) || now - entry.FirstSeen > 15_000)
                {
                    entry = new IpFrag { FirstSeen = now };
                    _ipFrags[key] = entry;
                }
                if (entry.Parts.Count > 64) return null;

                if (fragOff == 0)
                {
                    entry.HeaderLen = ihl;
                    entry.Header = new byte[ihl];
                    Array.Copy(data, ipOffset, entry.Header, 0, ihl);
                }
                if (!moreFrag && fragOff > 0) entry.TotalLen = fragOff + frag.Length;
                if (!entry.Parts.Any(p => p.Off == fragOff)) entry.Parts.Add((fragOff, frag));
                if (entry.TotalLen < 0 || entry.Header is null) return null;

                entry.Parts.Sort((a, b) => a.Off - b.Off);
                var cursor = 0;
                foreach (var p in entry.Parts)
                {
                    if (p.Off > cursor) return null;
                    if (p.Off + p.Data.Length > cursor) cursor = p.Off + p.Data.Length;
                }
                if (cursor < entry.TotalLen) return null;

                var full = new byte[entry.TotalLen];
                Array.Copy(entry.Header, 0, full, 0, entry.HeaderLen);
                foreach (var p in entry.Parts)
                {
                    if (p.Off >= entry.TotalLen) continue;
                    Array.Copy(p.Data, 0, full, p.Off, Math.Min(p.Data.Length, entry.TotalLen - p.Off));
                }
                _ipFrags.Remove(key);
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
            public long FirstSeen;
            public int HeaderLen;
            public byte[]? Header;
            public int TotalLen = -1;
            public List<(int Off, byte[] Data)> Parts = new();
        }
    }
}
