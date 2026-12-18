using System;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using TrustSP.Helpers.MiniMap;
using TrustSP.Models.Heading;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Implementations;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Heading
{
    /// <summary>
    /// 小地图朝向服务：裁剪小地图 → ArrowHeadingMatcher 匹配 → 阈值/中心校验 → 发布事件。
    /// DI 单例：业务方一律通过 IHeadingService 使用；Start/Stop 在 UI 线程调用（幂等）。
    /// 实时循环用 CancellationTokenSource + Task.Delay(token)（红线 6）；Dispose 仅归容器（红线 7）。
    /// 循环内日志限流：首次成功必记；之后朝向变化 ≥15° 或距上次记录 ≥2s 才记，避免刷屏。
    /// </summary>
    public sealed class MinimapHeadingService : IHeadingService, IDisposable
    {
        private readonly ILogService _logService;
        private readonly IConfigService _configService;
        private readonly IMapMatchService _mapMatchService;
        private readonly AutomationService _automationService;
        private readonly ArrowHeadingMatcher _matcher = new();
        private MinimapHeadingConfig _cfg = new();
        private MapMatchConfig _mapCfg = new();   // Start 时快照（裁图参数），按钮路径实时读
        private CancellationTokenSource? _cts;    // 不显式 Dispose：避免与循环内 Task.Delay(token) 竞争；会话级对象由 GC 回收
        private Task? _loopTask;
        private bool _running;
        private bool _disposed;
        private HeadingResult? _latest;
        private double _lastLoggedHeading = double.NaN;
        private long _lastLogMs;

        public event Action<HeadingResult>? HeadingChanged;
        public event Action<string>? StatusChanged;

        public bool IsRunning => Volatile.Read(ref _running);
        public HeadingResult? Latest => Volatile.Read(ref _latest);

        public MinimapHeadingService(
            ILogService logService,
            IConfigService configService,
            IMapMatchService mapMatchService,
            AutomationService automationService)
        {
            _logService = logService;
            _configService = configService;
            _mapMatchService = mapMatchService;
            _automationService = automationService;
        }

        public void Start()
        {
            if (Volatile.Read(ref _running)) return;
            var app = _configService.Load();      // 每次会话取最新配置（同 PositionService 语义）
            _cfg = app.Heading;
            _mapCfg = app.MapMatch;
            _lastLoggedHeading = double.NaN;
            _lastLogMs = 0;
            _cts = new CancellationTokenSource();
            Volatile.Write(ref _running, true);
            _loopTask = Task.Run(() => LoopAsync(_cts.Token));
            _logService.LogInfo($"[小地图朝向] 实时检测启动 | 步长={_cfg.RotationStepDeg}°/{_cfg.FineStepDeg}° 阈值={_cfg.MinConfidence:F2} 周期={_cfg.LoopIntervalMs}ms");
            StatusChanged?.Invoke("朝向检测已启动");
        }

        public void Stop()
        {
            if (!Volatile.Read(ref _running)) return;
            Volatile.Write(ref _running, false);
            _cts?.Cancel();
            StatusChanged?.Invoke("朝向检测已停止");
        }

        public HeadingResult? Detect(Mat fullFrame)
        {
            var app = _configService.Load();
            using var minimap = _mapMatchService.ExtractMinimapSample(
                fullFrame, app.MapMatch.MinimapCenterX, app.MapMatch.MinimapCenterY, app.MapMatch.MinimapRadius, false);
            if (minimap == null || minimap.Empty())
            {
                _logService.LogWarning("[小地图朝向] 裁剪小地图失败: 取值区越界，请检查圆心/半径");
                return null;
            }
            return DetectWithLog(minimap, app.Heading);
        }

        public HeadingResult? DetectMinimap(Mat minimap)
            => DetectWithLog(minimap, _configService.Load().Heading);

        private HeadingResult? DetectWithLog(Mat minimap, MinimapHeadingConfig cfg)
        {
            var r = RunMatch(minimap, cfg, out var reason);
            if (r == null) _logService.LogWarning($"[小地图朝向] 识别失败 {reason}");
            return r;
        }

        /// <summary>核心匹配 + 阈值/中心校验（静默，日志由调用方决定）。成功时写入 Latest 并返回。</summary>
        private HeadingResult? RunMatch(Mat minimap, MinimapHeadingConfig cfg, out string? failReason)
        {
            var raw = _matcher.Match(minimap,
                Math.Max(1, cfg.RotationStepDeg), Math.Max(1, cfg.FineStepDeg),
                Math.Max(8, cfg.ArrowTemplateSizePx), out var matcherReason);
            if (raw == null) { failReason = matcherReason; return null; }

            var heading = (raw.Value.RotationDeg + cfg.AssetBaseHeadingDeg) % 360;
            if (heading < 0) heading += 360;

            if (raw.Value.Confidence < cfg.MinConfidence)
            {
                failReason = $"置信度 {raw.Value.Confidence:F2} < 阈值 {cfg.MinConfidence:F2}";
                return null;
            }
            // 中心校验：小地图固定、箭头恒在取值圆心附近，偏离过大必是误匹配（如黄色道路）
            var dx = raw.Value.ArrowCenter.X - minimap.Cols / 2.0;
            var dy = raw.Value.ArrowCenter.Y - minimap.Rows / 2.0;
            var dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > cfg.MaxArrowCenterOffsetPx)
            {
                failReason = $"匹配中心偏离小地图中心 {dist:F0}px > {cfg.MaxArrowCenterOffsetPx}px";
                return null;
            }

            failReason = null;
            return new HeadingResult(heading, raw.Value.Confidence, raw.Value.ArrowBounds,
                new Point2f(raw.Value.ArrowCenter.X, raw.Value.ArrowCenter.Y), DateTime.Now);
        }

        private async Task LoopAsync(CancellationToken token)
        {
            var wasOk = false;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_automationService.CurrentHwnd == IntPtr.Zero)
                    {
                        if (wasOk) { wasOk = false; StatusChanged?.Invoke("识别中断: 截图器未开启"); }
                    }
                    else
                    {
                        using var frame = _automationService.GetLatestFrame();
                        if (frame != null && !frame.Empty())
                        {
                            // 循环内 saveSample 恒为 false：10Hz 落采样图会刷爆磁盘
                            using var minimap = _mapMatchService.ExtractMinimapSample(
                                frame, _mapCfg.MinimapCenterX, _mapCfg.MinimapCenterY, _mapCfg.MinimapRadius, false);
                            if (minimap != null && !minimap.Empty())
                            {
                                var r = RunMatch(minimap, _cfg, out var reason);
                                if (r != null)
                                {
                                    Volatile.Write(ref _latest, r);
                                    HeadingChanged?.Invoke(r);
                                    if (!wasOk) { wasOk = true; StatusChanged?.Invoke("已识别朝向"); LogSuccess(r, force: true); }
                                    else LogSuccess(r, force: false);
                                }
                                else if (wasOk)
                                {
                                    wasOk = false;
                                    StatusChanged?.Invoke($"识别失败: {reason}");
                                    _logService.LogWarning($"[小地图朝向] 识别失败 {reason}");
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) // 不吞取消：取消只会发生在下面的 Delay
                {
                    _logService.LogWarning($"[小地图朝向] 检测循环异常: {ex.Message}");
                }
                try { await Task.Delay(Math.Max(20, _cfg.LoopIntervalMs), token); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void LogSuccess(HeadingResult r, bool force)
        {
            var now = Environment.TickCount64;
            var changed = double.IsNaN(_lastLoggedHeading) || AngularDelta(r.HeadingDegrees, _lastLoggedHeading) >= 15.0;
            if (!force && !changed && now - _lastLogMs < 2000) return;
            _lastLoggedHeading = r.HeadingDegrees;
            _lastLogMs = now;
            _logService.LogInfo($"[小地图朝向] 朝向={r.HeadingDegrees:F1}° 置信度={r.Confidence:F2} " +
                                $"框=({r.ArrowBounds.X},{r.ArrowBounds.Y},{r.ArrowBounds.Width}×{r.ArrowBounds.Height})");
        }

        private static double AngularDelta(double a, double b)
        {
            var d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }

        public void Dispose()
        {
            if (_disposed) return;
            Stop();               // 幂等；循环收到取消后自行退出
            _matcher.Dispose();
            _disposed = true;
        }
    }
}
