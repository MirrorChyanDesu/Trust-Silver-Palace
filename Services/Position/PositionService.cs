using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers.Utils;
using TrustSP.Models.Position;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Position
{
    /// <summary>
    /// 抓包定位服务：独立抓包 → 自动探测 prefix/端口 → field87 通用位宽解码 →
    /// 世界坐标换算成地图像素 → 发布 PositionChanged 事件。
    /// DI 单例：业务方一律通过 <see cref="IPositionService"/> 使用；页面/模块离开只 Stop()，
    /// Dispose 仅由容器在程序退出时执行。Start/Stop 需在同一线程（UI）调用，非并发安全。
    /// </summary>
    public sealed class PositionService : IPositionService, IDisposable
    {
        private readonly PositionCaptureSource _capture = new();
        private readonly PositionDecoder.Transport _transport = new();
        private readonly PositionCaptureLogger _log = new();
        private readonly ILogService _logService;
        private readonly IConfigService _configService;
        private PositionCaptureConfig _cfg = new();
        private bool _traceEnabledBeforeStart; // [审查修复#2] 记录全局 TRACE 原状态，Stop 时恢复而非一律 false
        // RX 面板日志：窗口汇总状态
        private long _lastRxLogMs;
        private int _rxPackets;          // 窗口内协议相关包数
        private long _rxBytes;           // 窗口内总字节
        private ushort _rxLo, _rxHi;     // 归一化端口对（min/max），避免收发方向翻转被误判为"变化"
        private byte _rxPrefix;
        private bool _rxHasState;
        // POS 面板日志：变化驱动 + 心跳
        private bool _posLoggedOnce;
        private double _lastLoggedX, _lastLoggedY;
        private string? _lastLoggedArea;
        private long _lastPosLogMs;
        private readonly object _probeLock = new();
        private readonly Dictionary<PositionDecoder.WireProfile, int> _probeHits = new();
        private PositionDecoder.WireProfile? _lockedProfile;
        private bool _running;
        // 租约所有者集合（UI 线程访问，与 Start/Stop 同契约）
        private readonly HashSet<string> _owners = new();
        private bool _disposed;
        private bool _firstFrameLogged;
        private bool _anyPacketReceived;
        private int _frameCount;
        private PositionSample? _latest;
        private double _mapScale = 30.501754;
        private double _originX = -398230.9;
        private double _originY = -318230.9;
        private const double FullMapSize = 26112;
        private readonly List<(double X, double Y, string Name)> _landmarks = new();

        // [一期] world_profiles 签名捕获：只写日志，不参与打点。二期状态机再启用切图。
        // 签名 = (usedBits, raw[0]) + 头部 32 字节 sha256 前16位；首字节只当快速索引。
        private string _mapId = "main";                       // 一期恒主城，不改现有行为
        private readonly Dictionary<(int bits, byte raw0), int> _seenSignatures = new();
        private int _signatureCount;

        public event Action<PositionSample>? PositionChanged;
        public event Action<string>? StatusChanged;

        public bool IsRunning => Volatile.Read(ref _running);
        public int FrameCount => Volatile.Read(ref _frameCount);
        public PositionSample? Latest => Volatile.Read(ref _latest);
        public string? DeviceName => _capture.DeviceName;
        public string ProfileText => _lockedProfile is null ? "探测中…" : $"prefix={_lockedProfile.Prefix} port={_lockedProfile.ServerPort} field={PositionDecoder.CoordinateFieldIndex}";

        public PositionService(ILogService logService, IConfigService configService)
        {
            _logService = logService;
            _configService = configService;
            LoadMapMeta();
            LoadLandmarks();
        }

        /// <summary>
        /// 获取抓包租约（所有者制引用计数）。同名 owner 重复调用幂等；
        /// 首个租约到达时物理启动，后续租约只计数，不打断进行中的会话（不重置探测/不重开看门狗）。
        /// 已知所有者："Engine"（启动页联动）、"MapPage"（地图页开关）、"Recorder"（录制）。
        /// 启动失败时回滚本次租约再抛出，避免计数虚高。
        /// </summary>
        public void Acquire(string owner)
        {
            if (string.IsNullOrEmpty(owner)) throw new ArgumentException("owner 不能为空", nameof(owner));
            if (!_owners.Add(owner)) return;                       // 同名重复：幂等
            if (_owners.Count > 1)
            {
                _logService.LogTrace($"[抓包定位] 租约 +1：{owner}（共 {_owners.Count} 个所有者，抓包继续）");
                return;
            }
            try { Start(); }                                       // 0→1：物理启动（Start 内部自带失败回滚）
            catch { _owners.Remove(owner); throw; }                // 启动失败：租约一并回滚，交给调用方提示
        }

        /// <summary>释放租约。最后一个租约释放时物理停止；未知/重复 owner 安全忽略。</summary>
        public void Release(string owner)
        {
            if (!_owners.Remove(owner)) return;                    // 未持有：安全忽略（引擎后到的对称释放靠这个兜住）
            if (_owners.Count == 0) { Stop(); return; }            // 1→0：物理停止
            _logService.LogTrace($"[抓包定位] 租约 -1：{owner}（剩余 {string.Join(",", _owners)}，抓包继续）");
        }

        public void Start()
        {
            if (_running) return;
            lock (_probeLock)
            {
                _probeHits.Clear();
                _lockedProfile = null;
            }
            Volatile.Write(ref _frameCount, 0);
            Volatile.Write(ref _latest, null);
            // [日志节流] 会话状态重置。顺带修复既有 bug：_firstFrameLogged/_anyPacketReceived
            // 原先跨会话残留，导致第二次启动不再打「首帧」INFO、10 秒看门狗失效
            _firstFrameLogged = false;
            _anyPacketReceived = false;
            _rxPackets = 0; _rxBytes = 0; _rxHasState = false; _lastRxLogMs = 0;
            _posLoggedOnce = false; _lastLoggedArea = null; _lastPosLogMs = 0;
            // [一期] 会话态重置：签名缓存 + 地图 ID。修复"二次启动残留上一会话签名"的既有 bug。
            _mapId = "main";
            _seenSignatures.Clear();
            _signatureCount = 0;
            _cfg = _configService.Load().PositionCapture; // 每次会话取最新配置，改参数无需重启软件
            // [网卡设置] 读取「网卡设置」弹窗保存的网卡；空 = 自动选择（第一张有 IPv4 的非回环网卡）
            var deviceName = string.IsNullOrWhiteSpace(_cfg.CaptureDeviceName) ? null : _cfg.CaptureDeviceName;
            _log.BeginSession($"设备={deviceName ?? "自动"} 自动探测 prefix × 端口（换服自适应）");
            // ↑ 顺带修正一个既有小 bug：原来这里读的是 _capture.DeviceName，
            //   但它在 Start 之前恒为 null，会话日志永远显示"自动"
            _traceEnabledBeforeStart = _logService.TraceEnabled; // [审查修复#2] 保存原状态
            Volatile.Write(ref _running, true); // [审查修复#3] 与读取端 Volatile.Read 配对；先置位，开闸瞬间首包即可被正常处理
            try
            {
                _logService.TraceEnabled = true; // 开闸：TRACE 通道只在此窗口内落盘
                _capture.Start(deviceName, OnUdp);   // [网卡设置] 传入配置的网卡名（原来固定传 null）
            }
            catch
            {
                // [审查修复#1] 启动失败必须回滚，否则 _running 残留 true，
                // 后续 Start() 永远被幂等判断挡住，IsRunning 也一直撒谎
                Volatile.Write(ref _running, false);
                _logService.TraceEnabled = _traceEnabledBeforeStart;
                _log.Flush();
                throw; // 交给调用方（VM）捕获并向用户提示
            }
            // 10 秒看门狗：开了但一个包都没收到 → 明确告警，不让用户猜
            _ = Task.Run(async () =>
            {
                await Task.Delay(10_000);
                if (!_anyPacketReceived && IsRunning)
                    _logService.LogWarning(
                        $"[抓包定位] 已开启但 10 秒未收到任何数据包，请检查网卡选择（当前：{DeviceName ?? "未知"}）——游戏流量可能走的是另一块网卡");
            });
            var msg = $"抓包已启动（{_capture.DeviceName}），正在探测 prefix/端口…";
            _log.WriteLine("[启动] " + msg);
            _logService.LogTrace("[抓包定位] TRACE 通道已开启");
            _logService.LogInfo($"[抓包定位] 已开启 | 网卡={DeviceName ?? "未知"} | 坐标摘要见「运行日志 → TRACE」（移动/换区/心跳时记录），逐帧明细见 Logs/CapturePosition_*.log");
            StatusChanged?.Invoke(msg);
        }

        public void Stop()
        {
            if (!_running) return;
            Volatile.Write(ref _running, false);
            _capture.Stop();
            _logService.LogTrace($"[抓包定位] TRACE 通道已关闭，共解码 {Volatile.Read(ref _frameCount)} 帧");
            _logService.TraceEnabled = _traceEnabledBeforeStart; // [审查修复#2] 恢复进入会话前的全局状态
            _log.WriteLine($"[停止] 共解码 {Volatile.Read(ref _frameCount)} 帧");
            _log.Flush();
            StatusChanged?.Invoke("抓包已停止");
        }

        private void OnUdp(ReadOnlySpan<byte> payload, ushort srcPort, ushort dstPort)
        {
            if (payload.IsEmpty) return;
            _anyPacketReceived = true;
            var prefix = (byte)(payload[0] & 0x3F);
            // 探测期：对每个 (prefix, 观察到的服务端端口) 组合尝试解码，命中计分。
            // 服务端端口 = 与本机通信的那一端；两种方向都试，解码器内部会按 inbound 校验。
            var candidates = _lockedProfile is null
                ? BuildCandidates(prefix, srcPort, dstPort)
                : (srcPort == _lockedProfile.ServerPort || dstPort == _lockedProfile.ServerPort)
                    ? new List<PositionDecoder.WireProfile> { _lockedProfile }
                    : new List<PositionDecoder.WireProfile>();
            // RX 面板日志：窗口汇总（默认 5s 一条）；端口/prefix 变化时立即结算旧窗口。
            // 端口对归一化（min/max）：收发方向翻转不算变化，否则每个包都会被误判为"变化"。
            if (candidates.Count > 0)
            {
                var lo = (ushort)Math.Min(srcPort, dstPort);
                var hi = (ushort)Math.Max(srcPort, dstPort);
                var nowMs = Environment.TickCount64;
                if (!_rxHasState || lo != _rxLo || hi != _rxHi || prefix != _rxPrefix)
                {
                    if (_rxHasState)
                        FlushRxSummary("端口/prefix 变化");
                    _rxHasState = true;
                    _rxLo = lo; _rxHi = hi; _rxPrefix = prefix;
                    _lastRxLogMs = nowMs;
                }
                _rxPackets++;
                _rxBytes += payload.Length;
                if (nowMs - _lastRxLogMs >= _cfg.RxLogThrottleMs)                {
                    FlushRxSummary(null);
                    _lastRxLogMs = nowMs;
                }
            }
            foreach (var profile in candidates)
            {
                try
                {
                    // inbound = 源端口是服务器端口（服务器下发）；field87 是 OUT（出站，本机→服务器）。
                    // 与 Python probe_xy 的 (sp == server_port) 判定一致。
                    var inbound = srcPort == profile.ServerPort;
                    _transport.ParseFields(payload, profile, inbound, (idx, raw, bits, inb) =>
                    {
                        // [一期] field18 世界组签名（inbound）：只写日志，不参与打点。
                        // 二期状态机从这里取签名做确认/纠正；一期保留观察通道，避免盲改现有行为。
                        if (idx == PositionDecoder.MapGroupFieldIndex && inb)
                        {
                            ObserveMapGroupSignature(raw, bits, profile.ServerPort);
                            return;
                        }
                        if (idx != PositionDecoder.CoordinateFieldIndex || inb) return;
                        if (!PositionDecoder.TryDecodeCoordinate(raw, bits, out var pt)) return;
                        if (profile.Prefix != prefix) return;
                        RegisterHit(profile);
                        Publish(pt, profile);
                    });
                }
                catch { /* 无关 UDP 静默 */ }
            }
        }

        /// <summary>
        /// [一期] 观察 field18 世界组签名：只写日志，不改 MapId、不切图、不打点。
        /// 签名 = (usedBits, raw[0]) + 头部 32 字节 SHA256 前16位（raw[0] 只当快速索引）。
        /// 每种签名首次出现记一条 INFO，后续只在计数节点记汇总，避免 245 帧刷屏。
        /// 二期状态机在这里做端口一致性检查 + 时间窗确认 + 矛盾 anomaly。
        /// </summary>
        private void ObserveMapGroupSignature(byte[] raw, int usedBits, ushort serverPort)
        {
            if (raw.Length == 0) return;
            var raw0 = raw[0];
            var key = (usedBits, raw0);
            _seenSignatures.TryGetValue(key, out var n);
            _seenSignatures[key] = n + 1;
            _signatureCount++;
            if (n != 0) return; // 每种签名只记首帧，其余计数
            var head = raw.Length >= 32 ? raw.AsSpan(0, 32) : raw.AsSpan();
            var hash = Convert.ToHexString(SHA256.HashData(head)).Substring(0, 16).ToLowerInvariant();
            var group = usedBits switch { 741 => "main", 597 => "4n", 789 => "bank", _ => "unknown" };
            _logService.LogTrace($"[抓包定位] 世界组签名 usedBits={usedBits} raw0=0x{raw0:x2} " +
                $"head32sha16={hash} group={group} port={serverPort}（一期只记录，不切图）");
        }

        /// <summary>结算当前 RX 窗口：包数 + 字节 + 端口对 + prefix，一条汇总落面板 TRACE。</summary>
        private void FlushRxSummary(string? reason)
        {
            if (_rxPackets == 0) return;
            var n = _rxPackets; var bytes = _rxBytes;
            _rxPackets = 0; _rxBytes = 0;
            PacketTrace.RxFolded(_logService, "UE", n, bytes,
                $"ports={_rxLo}<->{_rxHi} prefix={_rxPrefix}" + (reason is null ? "" : $" | {reason}"));
        }

        private List<PositionDecoder.WireProfile> BuildCandidates(byte prefix, ushort sp, ushort dp)
        {
            // 换服会换 prefix 和端口（实测 prefix 0/8/16、端口 30102/30192/30212 都出现过），不能硬编码。
            // prefix 取自当前包实际读出的值（非遍历），放开不会爆炸。
            // 把观察到的每个 UDP 端口都作为候选；field87 解码校验 + 连续命中会过滤误判。
            var ports = new HashSet<ushort> { sp, dp };
            var list = new List<PositionDecoder.WireProfile>(2);
            foreach (var port in ports)
            {
                var p = new PositionDecoder.WireProfile(prefix, 3, 219, port);
                if (p.IsValid) list.Add(p);
            }
            return list;
        }

        private void RegisterHit(PositionDecoder.WireProfile profile)
        {
            lock (_probeLock)
            {
                if (_lockedProfile is null)
                {
                    _probeHits.TryGetValue(profile, out var n);
                    _probeHits[profile] = n + 1;
                    // 连续命中同一组合达到阈值即锁定，避免偶发误判。
                    if (_probeHits[profile] >= _cfg.LockFrameCount)                    {
                        _lockedProfile = profile;
                        var msg = $"已锁定：{ProfileText}";
                        _log.WriteLine("[锁定] " + msg);
                        StatusChanged?.Invoke(msg);
                    }
                }
            }
        }

        private void Publish(PositionDecoder.WorldPoint pt, PositionDecoder.WireProfile profile)
        {
            if (!_firstFrameLogged)
            {
                _firstFrameLogged = true;
                _logService.LogInfo($"[抓包定位] 已收到首帧定位 | X={pt.X:F0} Y={pt.Y:F0} Z={pt.Z:F0}");
            }
            var px = (pt.X - _originX) / _mapScale;
            var py = (pt.Y - _originY) / _mapScale;
            var area = FindNearestArea(pt.X, pt.Y, _mapId);
            // 一期 _mapId 恒 "main"，sample.MapId 与现有行为一致；二期由状态机切图时改 _mapId。
            var frameNo = Interlocked.Increment(ref _frameCount);
            var sample = new PositionSample(pt.X, pt.Y, pt.Z, px, py, pt.Width, area, DateTime.Now, _mapId);
            Volatile.Write(ref _latest, sample);
            _log.WriteFrame(frameNo, profile.Prefix, profile.ServerPort, PositionDecoder.CoordinateFieldIndex, pt.UsedBits, pt.Width, pt.X, pt.Y, pt.Z, px, py, area);
            LogPosTrace(frameNo, pt, px, py, area);
            PositionChanged?.Invoke(sample);
        }

        /// <summary>
        /// 面板 POS 日志：变化驱动（移动 ≥ TracePosMinMoveCm 或区域变化）+ 心跳（TraceHeartbeatSec）。
        /// 文件日志（WriteFrame）仍逐帧记录；面板只看摘要，排障看文件。
        /// </summary>
        private void LogPosTrace(int frameNo, PositionDecoder.WorldPoint pt, double px, double py, string area)
        {
            var isFirst = !_posLoggedOnce;
            var dx = pt.X - _lastLoggedX;
            var dy = pt.Y - _lastLoggedY;
            var minCm = _cfg.TracePosMinMoveCm;
            var moved = isFirst || dx * dx + dy * dy >= minCm * minCm;
            var areaChanged = isFirst || !string.Equals(area, _lastLoggedArea, StringComparison.Ordinal);
            var heartbeat = !isFirst && Environment.TickCount64 - _lastPosLogMs >= _cfg.TraceHeartbeatSec * 1000L;
            if (!moved && !areaChanged && !heartbeat) return;
            var reason = isFirst ? "首帧" : areaChanged ? "换区" : moved ? "移动" : "心跳";
            _posLoggedOnce = true;
            _lastLoggedX = pt.X; _lastLoggedY = pt.Y;
            _lastLoggedArea = area;
            _lastPosLogMs = Environment.TickCount64;
            _logService.LogTrace($"[抓包定位] POS #{frameNo} X={pt.X} Y={pt.Y} Z={pt.Z} " +
                $"px={px:F1} py={py:F1} area={area} | {reason}");
        }

        private string FindNearestArea(double x, double y, string mapId)
        {
            // [一期] 非主城图不再套用主城地标（修既有 bug）；一期 mapId 恒 "main"，行为不变。
            // 二期状态机切到 4n/bank 后，这里返回地图/楼层名，由世界组参数算区域。
            if (!string.Equals(mapId, "main", StringComparison.Ordinal))
                return mapId switch { "4n" => "4N 区域", "bank" => "银行区域", _ => "未知区域" };
            string best = "未知区域";
            double bestD = double.MaxValue;
            foreach (var lm in _landmarks)
            {
                var dx = lm.X - x;
                var dy = lm.Y - y;
                var d = dx * dx + dy * dy;
                if (d < bestD)
                {
                    bestD = d;
                    best = lm.Name;
                }
            }
            // 超过配置半径不强行归属
            var r = _cfg.AreaMatchRadiusMeters;            return bestD > r * r ? "野外" : best;
        }

        private void LoadMapMeta()
        {
            try
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "NTEMaps", "map_data", "map_meta.json");
                if (!File.Exists(path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.TryGetProperty("scale", out var s)) _mapScale = s.GetDouble();
                if (root.TryGetProperty("origin", out var o))
                {
                    if (o.TryGetProperty("x", out var ox)) _originX = ox.GetDouble();
                    if (o.TryGetProperty("y", out var oy)) _originY = oy.GetDouble();
                }
            }
            catch { /* 用默认参数 */ }
        }

        private void LoadLandmarks()
        {
            try
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "NTEMaps", "map_data", "coords_ALL.json");
                if (!File.Exists(path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (!el.TryGetProperty("x", out var xe) || !el.TryGetProperty("y", out var ye)) continue;
                    string? name = null;
                    if (el.TryGetProperty("icon_name", out var n1)) name = n1.GetString();
                    if (string.IsNullOrEmpty(name) && el.TryGetProperty("area_name", out var n2)) name = n2.GetString();
                    if (!string.IsNullOrEmpty(name)) _landmarks.Add((xe.GetDouble(), ye.GetDouble(), name!));
                }
            }
            catch { /* 地标可选 */ }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();       // 幂等；未运行时直接跳过
            _log.Dispose();
            _disposed = true;
        }
    }
}
