using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;
using OpenCvSharp;
using TrustSP.Models.Macro;
using TrustSP.Models.Position;
using TrustSP.Models.Heading;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Macro;

namespace TrustSP.Tests.Position
{
    /// <summary>
    /// 朝向跟随位置记录的验收测试：
    /// ① 有朝向时无条件记录三件套（角度/年龄/置信度）；
    /// ② 无朝向服务或识别未成功时记 null、录制不受影响；
    /// ③ JSON 双向兼容（旧文件读新类为 null、新字段可 round-trip）。
    /// </summary>
    public class PositionTrackRecorderHeadingTests
    {
        private static PositionSample Sample() => new(
            X: 1837, Y: 74815, Z: 15059, MapPx: 13116.2, MapPy: 12886.0,
            Width: 18, AreaName: "野外", Timestamp: DateTime.Now);

        [Fact]
        public void RecordsHeadingTriple_WhenLatestAvailable()
        {
            // 朝向样本在 300ms 前产生（模拟独立时钟的滞后）
            var heading = new HeadingResult(123.4, 0.95, default, default, DateTime.Now.AddMilliseconds(-300));
            var headingSvc = new FakeHeadingService(heading);
            var posSvc = new FakePositionService(Sample());

            using var rec = new PositionTrackRecorder(posSvc, headingSvc);
            var snap = rec.Snapshot();

            Assert.Single(snap);   // 构造时种子帧触发一次 Add
            Assert.Equal(123.4, snap[0].HeadingDeg);
            Assert.Equal(0.95, snap[0].HeadingConf);
            Assert.NotNull(snap[0].HeadingAgeMs);
            // age ≈ 300ms（写入时刻算好，与相对时钟无关）；给调度留余量
            Assert.InRange(snap[0].HeadingAgeMs.GetValueOrDefault(), 250, 3000);
        }

        [Fact]
        public void RecordsNullHeading_WhenNoHeadingService()
        {
            var posSvc = new FakePositionService(Sample());
            using var rec = new PositionTrackRecorder(posSvc);   // 不注入朝向服务
            var snap = rec.Snapshot();

            Assert.Single(snap);
            Assert.Null(snap[0].HeadingDeg);
            Assert.Null(snap[0].HeadingAgeMs);
            Assert.Null(snap[0].HeadingConf);
            // 坐标不受影响
            Assert.Equal(1837, snap[0].Position.X);
        }

        [Fact]
        public void RecordsNullHeading_WhenLatestNeverSucceeded()
        {
            var headingSvc = new FakeHeadingService(null);   // 识别从未成功 → Latest = null
            var posSvc = new FakePositionService(Sample());
            using var rec = new PositionTrackRecorder(posSvc, headingSvc);
            var snap = rec.Snapshot();

            Assert.Single(snap);
            Assert.Null(snap[0].HeadingDeg);
            Assert.Null(snap[0].HeadingAgeMs);
            Assert.Null(snap[0].HeadingConf);
        }

        [Fact]
        public void HeadingFields_SerializeRoundTrip()
        {
            var p = new PositionTrackPoint
            {
                TimeMs = 1000,
                Position = new PositionSnapshot { X = 1, Y = 2 },
                HeadingDeg = 270.5,
                HeadingAgeMs = 120,
                HeadingConf = 0.93
            };
            var json = JsonSerializer.Serialize(p);
            Assert.Contains("HeadingDeg", json);
            Assert.Contains("HeadingAgeMs", json);
            Assert.Contains("HeadingConf", json);

            var back = JsonSerializer.Deserialize<PositionTrackPoint>(json);
            Assert.NotNull(back);
            Assert.Equal(270.5, back!.HeadingDeg);
            Assert.Equal(120, back.HeadingAgeMs);
            Assert.Equal(0.93, back.HeadingConf);
        }

        [Fact]
        public void OldJsonWithoutHeading_DeserializesAsNull()
        {
            // 模拟旧版本写出的轨迹点（无朝向字段）→ 新代码读取应为 null，不抛异常
            const string oldJson = @"{
                ""TimeMs"": 500,
                ""Position"": { ""X"": 10.0, ""Y"": 20.0, ""Timestamp"": ""2026-12-11T05:00:00"" }
            }";
            var p = JsonSerializer.Deserialize<PositionTrackPoint>(oldJson);
            Assert.NotNull(p);
            Assert.Equal(500, p!.TimeMs);
            Assert.Null(p.HeadingDeg);
            Assert.Null(p.HeadingAgeMs);
            Assert.Null(p.HeadingConf);
        }

        // ---- 最小 Fake：只用 Latest 触发 Recorder 种子帧，无需事件 ----
        private sealed class FakeHeadingService : IHeadingService
        {
            public FakeHeadingService(HeadingResult? latest) { Latest = latest; }
            public event Action<HeadingResult>? HeadingChanged { add { } remove { } }
            public event Action<string>? StatusChanged { add { } remove { } }
            public bool IsRunning => true;
            public HeadingResult? Latest { get; }
            public HeadingResult? Detect(Mat fullFrame) => Latest;
            public HeadingResult? DetectMinimap(Mat minimap) => Latest;
            public void Start() { }
            public void Stop() { }
        }

        private sealed class FakePositionService : IPositionService
        {
            public FakePositionService(PositionSample? latest) { Latest = latest; }
            public event Action<PositionSample>? PositionChanged { add { } remove { } }
            public event Action<string>? StatusChanged { add { } remove { } }
            public bool IsRunning => true;
            public int FrameCount => 1;
            public PositionSample? Latest { get; }
            public string? DeviceName => "fake";
            public string ProfileText => "fake";
            public void Start() { }
            public void Stop() { }
            public void Acquire(string owner) { }
            public void Release(string owner) { }
        }
    }
}
