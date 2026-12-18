using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using TrustSP.Models.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dps.Local
{
    /// <summary>
    /// 本地 DPS 引擎：进程内完成抓包、UE 包解码、命中聚合，对外实现 IDpsCoreService，
    /// 可直接替代 DpsCoreService（基于 Nte-Dps.exe sidecar 的实现）。
    /// 
    /// 与旧实现的契约对齐：
    ///   - 事件在工作线程触发，UI 订阅方自行派发（与 DpsCoreService 一致）
    ///   - 只走 UDP（DPS 流量为 UDP），不做 TCP 流重组
    ///   - DetectAsync 返回推荐网卡；StartCaptureAsync 启动抓包并持续喂解码器
    /// </summary>
    public sealed class DpsLocalEngine : IDpsCoreService, IDisposable
    {
        private const string LocalCoreVersion = "local-1.0.0";
        private const int MaxAxisLimit = 500;
        private const int MinAxisLimit = 1;
        private const int SummaryTickMs = 1000; // 汇总摘要的间隔

        private readonly ILogService _log;
        private readonly DpsCaptureSource _capture;
        private readonly DpsTransportDecoder _decoder20;
        private readonly DpsTransportDecoder _decoder25;
        private readonly DpsTransportDecoder _decoder28;
        private readonly DpsBattleLedger _ledger;
        private readonly System.Threading.Timer _summaryTimer;

        private bool _captureRunning;
        private bool _disposed;
        private DateTimeOffset _battleStartTime;
        private readonly List<string> _diagnosedPrefixes = new();

        public bool IsCoreRunning => !_disposed;
        public bool IsCaptureRunning => _captureRunning;
        public string CoreVersion => LocalCoreVersion;

        public event Action<DpsBattleSummaryDto>? BattleSummaryReceived;
        public event Action<DpsCaptureStatusDto>? CaptureStatusReceived;
        public event Action<bool>? CoreStateChanged;
        public event Action<string, string>? DiagnosticReceived;
        // 旧本地引擎实现：为满足 IDpsCoreService 接口保留声明，本实现永不触发阵亡事件。
#pragma warning disable CS0067 // 从不使用事件
        public event Action<DpsCharacterDeathDto>? CharacterDeathDetected;
#pragma warning restore CS0067

        public DpsLocalEngine(ILogService log)
        {
            _log = log;
            _capture = new DpsCaptureSource(log);
            _decoder20 = new DpsTransportDecoder(DpsWireProfile.Prefix20);
            _decoder25 = new DpsTransportDecoder(DpsWireProfile.Prefix25);
            _decoder28 = new DpsTransportDecoder(DpsWireProfile.Prefix28);
            _ledger = new DpsBattleLedger(DpsWireProfile.Prefix25);
            _summaryTimer = new System.Threading.Timer(_ => TickSummary(), null,
                Timeout.Infinite, Timeout.Infinite);
        }

        public Task<DpsCaptureDetectResult> DetectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = _capture.Detect();
            _log.LogInfo($"[DPS-LOCAL] 检测完成：游戏={result.GameProcessDetected}，" +
                         $"网卡={result.Devices.Count}，推荐={result.RecommendedDevice ?? "(无)"}");
            return Task.FromResult(result);
        }

        public async Task StartCaptureAsync(string? deviceName, CancellationToken cancellationToken)
        {
            if (_captureRunning) return;
            cancellationToken.ThrowIfCancellationRequested();

            _capture.Start(deviceName, OnUdpPayload);
            _captureRunning = true;
            _battleStartTime = DateTimeOffset.UtcNow;
            _ledger.Reset();
            _summaryTimer.Change(SummaryTickMs, SummaryTickMs);

            RaiseCoreStateChanged(true);
            _log.LogInfo("[DPS-LOCAL] 本地抓包已启动。");
            await Task.CompletedTask;
        }

        public async Task StopCaptureAsync(CancellationToken cancellationToken)
        {
            if (!_captureRunning) return;
            _captureRunning = false;
            _summaryTimer.Change(Timeout.Infinite, Timeout.Infinite);
            try { _capture.Stop(); }
            catch (Exception ex) { _log.LogWarning($"[DPS-LOCAL] 停止抓包异常：{ex.Message}"); }
            RaiseCoreStateChanged(false);
            _log.LogInfo("[DPS-LOCAL] 本地抓包已停止。");
            await Task.CompletedTask;
        }

        public async Task ResetBattleAsync(CancellationToken cancellationToken)
        {
            _ledger.Reset();
            _battleStartTime = DateTimeOffset.UtcNow;
            _log.LogInfo("[DPS-LOCAL] 战斗数据已重置。");
            await Task.CompletedTask;
        }

        public Task<DpsBattleTimelineDto?> GetTimelineAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<DpsBattleTimelineDto?>(_ledger.BuildTimeline());
        }

        public Task<DpsBattleAxisPageDto?> GetAxisPageAsync(
            string? cursor, int limit, CancellationToken cancellationToken)
        {
            if (limit is < MinAxisLimit or > MaxAxisLimit)
                throw new ArgumentOutOfRangeException(nameof(limit), "逐击分页 limit 必须在 1～500。");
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

        /// <summary>抓包回调：对每个 UDP payload 用所有已注册 profile 尝试解码。</summary>
        private void OnUdpPayload(
            ReadOnlySpan<byte> payload, string srcIp, string dstIp,
            ushort srcPort, ushort dstPort, bool inbound)
        {
            try
            {
                // 尝试所有已知 wire 布局；能解出 RPC 的即为当前游戏版本的真实布局。
                IReadOnlyList<DpsRpc>? events = null;
                var lastError = string.Empty;
                foreach (var profile in DpsWireProfile.All)
                {
                    var decoder = profile.ComponentPrefix switch
                    {
                        20 => _decoder20,
                        25 => _decoder25,
                        28 => _decoder28,
                        _ => throw new DpsWireException("UNSUPPORTED_PROFILE", $"未知 profile prefix={profile.ComponentPrefix}")
                    };
                    try { events = decoder.Datagram(payload, inbound); break; }
                    catch (DpsWireException ex) { lastError = ex.Message; }
                }

                if (events is null || events.Count == 0)
                {
                    // 所有 profile 都失败：记录前 8 字节作为诊断，帮助标定当前版本的 prefix。
                    // 限流：同一个前缀只记一次，避免刷屏。
                    var len = Math.Min(payload.Length, 8);
                    var parts = new string[len];
                    for (var i = 0; i < len; i++) parts[i] = payload[i].ToString("X2");
                    var firstBytes = string.Join(" ", parts);
                    var diagKey = $"prefix-diag:{firstBytes}";
                    if (!_diagnosedPrefixes.Contains(diagKey))
                    {
                        _diagnosedPrefixes.Add(diagKey);
                        if (_diagnosedPrefixes.Count > 64) _diagnosedPrefixes.RemoveAt(0);
                        _log.LogWarning($"[DPS-LOCAL] 未知 wire 布局，前8字节={firstBytes}，长度={payload.Length}，最后错误={lastError}");
                    }
                    return;
                }

                foreach (var evt in events)
                    _ledger.Apply(evt);

                // 有新命中时立即触发一次摘要（界面会按需刷新）
                if (_ledger.HitCount > 0 && events.OfType<DpsSettlementEvent>().Any())
                {
                    RaiseBattleSummary();
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[DPS-LOCAL] payload 解析异常：{ex.Message}");
                DiagnosticReceived?.Invoke("warning", ex.Message);
            }
        }

        private void TickSummary()
        {
            try { RaiseBattleSummary(); }
            catch (Exception ex) { _log.LogDebug($"[DPS-LOCAL] 摘要汇总异常：{ex.Message}"); }
        }

        private void RaiseBattleSummary()
        {
            try { BattleSummaryReceived?.Invoke(_ledger.BuildSummary()); }
            catch (Exception ex) { _log.LogWarning($"[DPS-LOCAL] 摘要事件订阅方异常：{ex.Message}"); }
        }

        private void RaiseCaptureStatus(string status)
        {
            try
            {
                CaptureStatusReceived?.Invoke(new DpsCaptureStatusDto
                {
                    Sequence = (ulong)_capture.Captured,
                    OperationId = "local",
                    Status = status,
                    Profile = "combat"
                });
            }
            catch (Exception ex) { _log.LogWarning($"[DPS-LOCAL] 状态事件异常：{ex.Message}"); }
        }

        private void RaiseCoreStateChanged(bool isRunning)
        {
            try { CoreStateChanged?.Invoke(isRunning); }
            catch (Exception ex) { _log.LogWarning($"[DPS-LOCAL] 核心状态事件异常：{ex.Message}"); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try { ShutdownAsync(new CancellationTokenSource(5000).Token).GetAwaiter().GetResult(); }
            catch { }
            _disposed = true;
        }
    }
}
