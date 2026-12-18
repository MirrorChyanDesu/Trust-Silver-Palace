using System;
using System.Collections.Generic;
using System.Diagnostics;
using TrustSP.Models.Macro;
using TrustSP.Models.Position;
using TrustSP.Services.Interfaces;
namespace TrustSP.Services.Macro
{
    /// <summary>
    /// 定位轨迹录制器：只订阅 IPositionService.PositionChanged，事件驱动、不去重、双时间戳。
    /// 与 MacroSession 完全独立（不装全局钩子），由 RecordPageViewModel 按录制模式编排启停。
    /// 线程：PositionChanged 由抓包回调线程触发，内部加锁采集；Snapshot/Count 可在 UI 线程调用。
    /// </summary>
    public sealed class PositionTrackRecorder : IDisposable
    {
        private readonly IPositionService? _positionService;
        private readonly IHeadingService? _headingService;   // 朝向诊断源（可空：无朝向服务时字段记 null，不影响录制）
        private readonly Stopwatch _stopwatch = new();
        private readonly object _lock = new();
        private readonly List<PositionTrackPoint> _points = new();
        private bool _disposed;
        /// <summary>已采集轨迹点数（线程安全）。</summary>
        public int Count
        {
            get { lock (_lock) return _points.Count; }
        }
        public PositionTrackRecorder(IPositionService? positionService, IHeadingService? headingService = null)
        {
            _positionService = positionService;
            _headingService = headingService;
            _stopwatch.Start();
            // 种子：把录制开始瞬间的最新帧记为 0ms 起点，首点不必等下一帧（Latest 为 null 则跳过）
            if (positionService?.Latest is { } latest)
                Add(latest);
            if (positionService != null)
                positionService.PositionChanged += OnPositionChanged;
        }
        private void OnPositionChanged(PositionSample sample) => Add(sample);
        private void Add(PositionSample sample)
        {
            var point = new PositionTrackPoint
            {
                TimeMs = (int)_stopwatch.ElapsedMilliseconds,
                Position = PositionSnapshot.From(sample) ?? new PositionSnapshot()
            };
            // 朝向诊断三件套：有 Latest 就无条件记（含过期/低置信度），失败不清空 Latest 故总能取到上次成功值。
            // HeadingAgeMs 在写入时刻算好——消费侧无需知道录制起点的墙钟时间即可判"这朝向当时多旧"。
            var heading = _headingService?.Latest;
            if (heading != null)
            {
                point.HeadingDeg = heading.HeadingDegrees;
                point.HeadingConf = heading.Confidence;
                var ageMs = (DateTime.Now - heading.Timestamp).TotalMilliseconds;
                point.HeadingAgeMs = (long)Math.Max(0, ageMs);
            }
            lock (_lock) _points.Add(point);
        }
        /// <summary>取轨迹副本（保存用）。不清空，可重复调用。</summary>
        public List<PositionTrackPoint> Snapshot()
        {
            lock (_lock) return new List<PositionTrackPoint>(_points);
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_positionService != null)
                _positionService.PositionChanged -= OnPositionChanged;
            _stopwatch.Stop();
        }
    }
}
