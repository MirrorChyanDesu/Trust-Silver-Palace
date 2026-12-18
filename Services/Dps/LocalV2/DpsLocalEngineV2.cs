using System.Collections.Concurrent;
using TrustSP.Helpers.Utils;
using TrustSP.Models.Dps;
using TrustSP.Services.Dps.Local;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dps.LocalV2
{
    /// <summary>
    /// 自研 DPS 引擎（标定版）：进程内抓包 + 按连接分流的 wire 解码 + 字节偏移归因 + 聚合。
    /// 不依赖 Nte-Dps.exe。实现 IDpsCoreService，可直接替换 DpsCoreService。
    /// 传输层复用已验证的 DpsTransportDecoder，通过其 RawFieldObserver 输出原始字段 payload。
    /// </summary>
    public sealed class DpsLocalEngineV2 : IDpsCoreService, IDisposable
    {
        private const string LocalCoreVersion = "local-v2-calibrated";
        // UI 推送提频到 250ms 让数字更跟手；统计日志单独节流到 1 秒一行，避免刷屏。
        private const int SummaryTickMs = 250;

        private readonly ILogService _log;
        private readonly DpsWireLayout _layout;
        private readonly DpsCaptureSource _capture;
        private readonly DpsCalibratedLedger _ledger;
        private readonly ConcurrentDictionary<DpsFlowKey, FlowState> _flows = new();
        private readonly System.Threading.Timer _summaryTimer;
        private readonly HashSet<string> _diagnosed = new();
        private readonly object _diagGate = new();
        // 自学习游戏服务器 IP（仅记录供日志核对，不用于拦截）。
        // 注意：这里绝不能做全局 prefix 白名单。实测同一场战斗里请求/结算可能走
        // 与心跳/其它 RPC 不同的 prefix，任何"只放行已学到 prefix"的过滤都会把
        // 真正的伤害包挡掉（表现：字段数冻结、请求=0、结算=0）。降噪只允许在
        // 解码器内部对"必然非法的数据报"做无异常早退，不能在网络层丢包。
        private readonly ConcurrentDictionary<string, byte> _gameServers = new();

        private bool _captureRunning;
        private bool _disposed;
        private long _fieldsSeen;
        private long _requestsSeen;
        private long _settlementsSeen;
        // 请求/结算字段 TRACE 上限：只打前若干个用于标定，避免每帧一条刷爆日志。
        private const int MaxTracedGameFields = 12;

        // 阵亡检测：本场战斗起始时间用于换算相对秒数；去重防止同一角色被双 lane / 重传重复上报。
        private DateTimeOffset _battleStart = DateTimeOffset.UtcNow;
        private DateTimeOffset _lastDeathAt = DateTimeOffset.MinValue;
        private uint _lastDeathCharId;
        private readonly object _deathGate = new();
        private DateTimeOffset _lastIdleDiag = DateTimeOffset.MinValue;
        private DateTimeOffset _lastStatLog = DateTimeOffset.MinValue;

        public bool IsCoreRunning => !_disposed;
        public bool IsCaptureRunning => _captureRunning;
        public string CoreVersion => LocalCoreVersion;

        public event Action<DpsBattleSummaryDto>? BattleSummaryReceived;
        public event Action<DpsCaptureStatusDto>? CaptureStatusReceived;
        public event Action<bool>? CoreStateChanged;
        public event Action<string, string>? DiagnosticReceived;
        public event Action<DpsCharacterDeathDto>? CharacterDeathDetected;

        public DpsLocalEngineV2(ILogService log) : this(log, DpsWireLayout.Current) { }

        internal DpsLocalEngineV2(ILogService log, DpsWireLayout layout)
        {
            _log = log;
            _layout = layout;
            _capture = new DpsCaptureSource(log);
            _ledger = new DpsCalibratedLedger();
            _summaryTimer = new System.Threading.Timer(_ => TickSummary(), null,
                Timeout.Infinite, Timeout.Infinite);
        }

        public Task<DpsCaptureDetectResult> DetectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = _capture.Detect();
            _log.LogInfo($"[DPS-V2] 检测完成：游戏={result.GameProcessDetected}，网卡={result.Devices.Count}，推荐={result.RecommendedDevice ?? "(无)"}");
            return Task.FromResult(result);
        }

        public async Task StartCaptureAsync(string? deviceName, CancellationToken cancellationToken)
        {
            if (_captureRunning) return;
            cancellationToken.ThrowIfCancellationRequested();

            ResetState();
            _capture.Start(deviceName, OnUdpPayload);
            _captureRunning = true;
            _summaryTimer.Change(SummaryTickMs, SummaryTickMs);
            RaiseCoreStateChanged(true);
            RaiseCaptureStatus("capturing");
            _log.LogInfo($"[DPS-V2] 抓包已启动：prefix={_layout.ComponentPrefix}，请求={_layout.RequestIndex}，结算={_layout.SettlementIndex}");
            await Task.CompletedTask;
        }

        public async Task StopCaptureAsync(CancellationToken cancellationToken)
        {
            if (!_captureRunning) return;
            _captureRunning = false;
            _summaryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            try { _capture.Stop(); }
            catch (Exception ex) { _log.LogWarning($"[DPS-V2] 停止抓包异常：{ex.Message}"); }
            RaiseCoreStateChanged(false);
            _log.LogInfo($"[DPS-V2] 抓包已停止。字段={_fieldsSeen}，请求={_requestsSeen}，结算={_settlementsSeen}，命中={_ledger.HitCount}");
            await Task.CompletedTask;
        }

        public async Task ResetBattleAsync(CancellationToken cancellationToken)
        {
            ResetState();
            _log.LogInfo("[DPS-V2] 战斗数据已重置。");
            await Task.CompletedTask;
        }

        private void ResetState()
        {
            _ledger.Reset();
            _flows.Clear();
            _gameServers.Clear();
            _fieldsSeen = _requestsSeen = _settlementsSeen = 0;
            _battleStart = DateTimeOffset.UtcNow;
            _lastDeathAt = DateTimeOffset.MinValue;
            _lastDeathCharId = 0;
        }

        public Task<DpsBattleTimelineDto?> GetTimelineAsync(CancellationToken cancellationToken)
            => Task.FromResult<DpsBattleTimelineDto?>(_ledger.BuildTimeline());

        public Task<DpsBattleAxisPageDto?> GetAxisPageAsync(string? cursor, int limit, CancellationToken cancellationToken)
        {
            if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
            return Task.FromResult<DpsBattleAxisPageDto?>(_ledger.BuildAxisPage(cursor, limit));
        }

        public async Task ShutdownAsync(CancellationToken cancellationToken)
        {
            if (_captureRunning) await StopCaptureAsync(cancellationToken);
            _summaryTimer.Dispose();
            _capture.Dispose();
            _disposed = true;
            RaiseCoreStateChanged(false);
            await Task.CompletedTask;
        }

        private void OnUdpPayload(
            ReadOnlySpan<byte> payload, string srcIp, string dstIp,
            ushort srcPort, ushort dstPort, bool inbound)
        {
            try
            {
                var local = inbound ? dstIp : srcIp;
                var remote = inbound ? srcIp : dstIp;
                var localPort = inbound ? dstPort : srcPort;
                var remotePort = inbound ? srcPort : dstPort;

                // prefix 只用于区分连接/解码器，绝不做白名单过滤。
                // 实测同一场战斗的请求(101)/结算(146)可能走与心跳不同的 prefix；
                // 任何"只放行已学到 prefix"的过滤都会把伤害包永久挡掉。
                var prefix = payload.IsEmpty ? (byte)0 : (byte)(payload[0] & 0x3F);

                var key = new DpsFlowKey(local, remote, localPort, remotePort, prefix);

                // 只有真正解出请求/结算字段才认定为游戏服务器，避免拿无关字段误判。
                var beforeGame = Interlocked.Read(ref _requestsSeen) + Interlocked.Read(ref _settlementsSeen);
                var state = _flows.GetOrAdd(key, _ => CreateFlow(prefix));
                state.Decoder.Datagram(payload, inbound);
                if (Interlocked.Read(ref _requestsSeen) + Interlocked.Read(ref _settlementsSeen) > beforeGame
                    && !_gameServers.ContainsKey(remote))
                {
                    _gameServers.TryAdd(remote, 0);
                    _log.LogInfo($"[DPS-V2] 已识别游戏服务器：{remote}（prefix={prefix}，仅记录不过滤）。");
                }
            }
            catch (DpsWireException ex)
            {
                DiagnoseOnce(ex.DomainCode + ":" + ex.Message);
            }
            catch (Exception ex)
            {
                DiagnoseOnce("PY:" + ex.GetType().Name + ":" + ex.Message);
            }
        }

        /// <summary>
        /// 每条连接用自己实测的 prefix 构造解码器 —— prefix 每次会话动态变化（实测 13/29/21），
        /// 写死会导致换会话后所有包被 prefix 校验拒绝。字段号等仍来自 layout。
        /// </summary>
        private FlowState CreateFlow(byte prefix)
        {
            var profile = new DpsWireProfile(
                prefix, _layout.Channel, _layout.FieldUpperExclusive,
                _layout.RequestIndex, _layout.SettlementIndex);
            var decoder = new DpsTransportDecoder(profile)
            {
                // 整块网卡抓包会收到大量无关 UDP；用游戏协议解码必然失败。
                // 静默模式让这些错误直接返回空，不再刷 VS 第一机会异常。
                SilentOnWireError = true
            };
            var codec = new DpsCalibratedCodec(_layout);
            decoder.RawFieldObserver = (index, raw, bits, inbound) =>
            {
                Interlocked.Increment(ref _fieldsSeen);
                try
                {
                    if (index == _layout.RequestIndex && !inbound)
                    {
                        var reqNo = Interlocked.Increment(ref _requestsSeen);
                        // ② 请求字段 TRACE：前若干个打 HEX，供换服/换版本标定时核对偏移。
                        if (_log.TraceEnabled && reqNo <= MaxTracedGameFields)
                            PacketTrace.Hex(_log, $"DPS-REQ#{reqNo}", raw, 96);
                        codec.DecodeRequest(raw, bits);
                    }
                    else if (index == _layout.SettlementIndex && inbound)
                    {
                        var setNo = Interlocked.Increment(ref _settlementsSeen);
                        // ② 结算字段 TRACE：前若干个打 HEX，供换服/换版本标定时核对伤害/HP 偏移。
                        if (_log.TraceEnabled && setNo <= MaxTracedGameFields)
                            PacketTrace.Hex(_log, $"DPS-SET#{setNo}", raw, 96);
                        // 阵亡检测与伤害记账彼此独立：阵亡包本身也含最后一击伤害，
                        // 两边各自解析同一 payload，互不干扰。
                        DetectCharacterDeath(raw);
                        foreach (var hit in codec.DecodeSettlement(raw, bits))
                            _ledger.Apply(hit);
                    }
                }
                catch (Exception ex)
                {
                    DiagnoseOnce("CODEC:" + ex.GetType().Name + ":" + ex.Message);
                }
            };
            return new FlowState(decoder, codec);
        }

        /// <summary>
        /// 从结算 payload 判定阵亡（@60==1 且 @43 为 4 位 ASCII 角色 ID）。
        /// 字段偏移由 UDP/Death.pcapng 实测标定；同一角色 2 秒内的重复包去重。
        /// 事件在抓包线程触发，UI 订阅方（DpsCharacterDeathViewModel）自行派发到 UI 线程。
        /// </summary>
        private void DetectCharacterDeath(ReadOnlySpan<byte> payload)
        {
            if (!DpsCharacterDeathDto.TryParse(payload, _battleStart, DateTimeOffset.UtcNow, out var dto)
                || dto is null) return;

            lock (_deathGate)
            {
                var now = DateTimeOffset.UtcNow;
                if (_lastDeathCharId == dto.CharId && now - _lastDeathAt < TimeSpan.FromSeconds(2)) return;
                _lastDeathCharId = dto.CharId;
                _lastDeathAt = now;
            }

            _log.LogInfo($"[DPS-V2] 角色阵亡：{dto.Name}({dto.CharId}) @ {dto.RelativeTimeSeconds:0.0}s 最后一击={dto.KillingBlowDamage:N0}");
            try { CharacterDeathDetected?.Invoke(dto); }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 阵亡事件异常：{ex.Message}"); }
        }

        private void DiagnoseOnce(string key)
        {
            lock (_diagGate)
            {
                if (_diagnosed.Contains(key)) return;
                _diagnosed.Add(key);
                if (_diagnosed.Count > 64) _diagnosed.Clear();
            }
            _log.LogDebug($"[DPS-V2] 解码跳过：{key}");
            try { DiagnosticReceived?.Invoke("debug", key); } catch { }
        }

        private void TickSummary()
        {
            try
            {
                if (_ledger.HitCount == 0)
                {
                    // 无命中时节流打印一次，便于确认数据卡在抓包/字段/请求/结算哪一层。
                    var now = DateTimeOffset.UtcNow;
                    if (now - _lastIdleDiag >= TimeSpan.FromSeconds(10))
                    {
                        _lastIdleDiag = now;
                        _log.LogInfo($"[DPS-V2 待命] 抓包={_capture.Captured} 字段={_fieldsSeen} " +
                                     $"请求={_requestsSeen} 结算={_settlementsSeen} 命中=0（尚未解出伤害）");
                    }
                    return;
                }
                var summary = _ledger.BuildSummary();
                BattleSummaryReceived?.Invoke(summary);

                // 日志节流到 1 秒一行（UI 推送是 250ms，别让日志刷屏）。
                var logNow = DateTimeOffset.UtcNow;
                if (logNow - _lastStatLog < TimeSpan.FromSeconds(1)) return;
                _lastStatLog = logNow;

                // 每秒把本次抓到的数据数出来，方便在日志里直接核对。
                // 账本已按方向分流：Characters 只含玩家输出；#0（boss 打角色）计入承受伤害。
                var parts = summary.Characters
                    .OrderByDescending(c => c.Damage)
                    .Select(c => $"{c.CharId} {c.Name}={c.Damage:F0}({c.Hits}击)");
                var line =
                    $"[DPS-V2 统计] 抓包={_capture.Captured} 字段={_fieldsSeen} 请求={_requestsSeen} " +
                    $"结算={_settlementsSeen} 命中={summary.TotalHits} 输出={summary.TotalDamage:F0} " +
                    $"承受={summary.TotalDamageTaken:F0} | {string.Join(" | ", parts)}";
                _log.LogInfo(line);
                // 同时打到 VS 输出窗口，调试时可直接看到（日志面板/文件走 LogInfo）。
                System.Diagnostics.Debug.WriteLine(line);
            }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 摘要异常：{ex.Message}"); }
        }

        private void RaiseCoreStateChanged(bool running)
        {
            try { CoreStateChanged?.Invoke(running); }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 状态事件异常：{ex.Message}"); }
        }

        private void RaiseCaptureStatus(string status)
        {
            try
            {
                CaptureStatusReceived?.Invoke(new DpsCaptureStatusDto
                {
                    Sequence = (ulong)Interlocked.Read(ref _fieldsSeen),
                    OperationId = "local-v2",
                    Status = status,
                    Profile = $"p{_layout.ComponentPrefix}/r{_layout.RequestIndex}/s{_layout.SettlementIndex}"
                });
            }
            catch (Exception ex) { _log.LogDebug($"[DPS-V2] 状态事件异常：{ex.Message}"); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try { ShutdownAsync(new CancellationTokenSource(5000).Token).GetAwaiter().GetResult(); }
            catch { }
            _disposed = true;
        }

        private sealed record FlowState(DpsTransportDecoder Decoder, DpsCalibratedCodec Codec);
    }
}
