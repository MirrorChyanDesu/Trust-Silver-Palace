using Xunit;
using TrustSP.Services.Game;

namespace TrustSP.Tests
{
    public class CaptureTests
    {
        [Fact]
        public void ScreenCapturer_NormalizeMode_ShouldParseCorrectly()
        {
            // ① = WGC，② = PrintWindow（2026-12-11 起互换编号）
            Assert.Equal("WGC", ScreenCapturer.NormalizeMode("① WGC"));
            Assert.Equal("PrintWindow", ScreenCapturer.NormalizeMode("② PrintWindow"));
            // 旧编号写法仍按引擎名识别，不会因为换编号而变引擎
            Assert.Equal("PrintWindow", ScreenCapturer.NormalizeMode("① PrintWindow"));
            Assert.Equal("BitBlt", ScreenCapturer.NormalizeMode("④ BitBlt"));
            Assert.Equal("Screen", ScreenCapturer.NormalizeMode("DXGI"));
            Assert.Equal("WGC", ScreenCapturer.NormalizeMode("WGC"));

            // 传空值应该默认给 WGC
            Assert.Equal("WGC", ScreenCapturer.NormalizeMode(null));
        }

        [Fact]
        public void ScreenCapturer_ModeDisplayName_ShouldUseCurrentNumbering()
        {
            // 旧配置里的旧编号会显示成当前编号
            Assert.Equal("② PrintWindow", ScreenCapturer.ModeDisplayName("① PrintWindow"));
            Assert.Equal("① WGC", ScreenCapturer.ModeDisplayName("② WGC"));
            Assert.Equal("① WGC", ScreenCapturer.ModeDisplayName(null));
            Assert.Equal("① WGC", ScreenCapturer.EngineDisplayNames[0]);
        }
    }
}