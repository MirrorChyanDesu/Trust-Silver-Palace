using System;
using OpenCvSharp;
using Xunit;
using TrustSP.Helpers;

namespace TrustSP.Tests
{
    /// <summary>Helpers/Imaging/ColorMatcher 的最小回归：颜色解析、区域找色包围盒、占比、单点比色。</summary>
    public class ColorMatcherTests
    {
        [Fact]
        public void ParseBgr_ShouldConvertRgbHexToBgr()
        {
            var c = ColorMatcher.ParseBgr("#efcf8a");
            Assert.Equal(0x8a, c.B);
            Assert.Equal(0xcf, c.G);
            Assert.Equal(0xef, c.R);

            // 允许不带 #
            var c2 = ColorMatcher.ParseBgr("fff5c4");
            Assert.Equal(0xc4, c2.B);
            Assert.Equal(0xf5, c2.G);
            Assert.Equal(0xff, c2.R);

            Assert.Throws<ArgumentException>(() => ColorMatcher.ParseBgr("zzz"));
        }

        [Fact]
        public void FindRegion_ShouldReturnPixelCountAndUnionBox()
        {
            using var frame = new Mat(200, 200, MatType.CV_8UC3, new Scalar(0, 0, 0));
            // BGR 对应 RGB efcf8a
            Cv2.Rectangle(frame, new Rect(40, 100, 30, 20), new Scalar(0x8a, 0xcf, 0xef), -1);

            int n = ColorMatcher.FindRegion(frame, new Rect(0, 0, 200, 200), "#efcf8a", 10, out var box);
            Assert.True(n > 0);
            Assert.Equal(40, box.X);
            Assert.Equal(100, box.Y);
            Assert.Equal(30, box.Width);
            Assert.Equal(20, box.Height);

            // 区域外找不到
            int n2 = ColorMatcher.FindRegion(frame, new Rect(0, 0, 30, 30), "#efcf8a", 10, out _);
            Assert.Equal(0, n2);
        }

        [Fact]
        public void ExistsRatioCompare_ShouldAgreeOnSyntheticImage()
        {
            using var frame = new Mat(100, 100, MatType.CV_8UC3, new Scalar(0, 0, 0));
            Cv2.Rectangle(frame, new Rect(0, 0, 100, 25), new Scalar(196, 245, 255), -1); // RGB fff5c4

            var roi = new Rect(0, 0, 100, 100);
            Assert.True(ColorMatcher.Exists(frame, roi, "fff5c4", 10, 40));
            Assert.Equal(0.25, ColorMatcher.Ratio(frame, roi, "fff5c4", 10), 2);
            Assert.True(ColorMatcher.Compare(frame, 5, 5, "fff5c4", 10));
            Assert.False(ColorMatcher.Compare(frame, 5, 80, "fff5c4", 10));
        }

        [Fact]
        public void BrightRatio_ShouldCountPixelsAboveThreshold()
        {
            using var frame = new Mat(10, 10, MatType.CV_8UC3, new Scalar(0, 0, 0));
            Cv2.Rectangle(frame, new Rect(0, 0, 10, 5), new Scalar(255, 255, 255), -1);
            Assert.Equal(0.5, ColorMatcher.BrightRatio(frame, new Rect(0, 0, 10, 10), 200), 2);
        }

        [Fact]
        public void HsvRatio_ShouldMatchPinkBandAndIgnoreGray()
        {
            using var frame = new Mat(100, 100, MatType.CV_8UC3, new Scalar(60, 60, 60));
            // 粉色 (BGR 180,120,255) → H 落 140~175 区间
            Cv2.Rectangle(frame, new Rect(0, 0, 100, 20), new Scalar(180, 120, 255), -1);

            double ratio = ColorMatcher.HsvRatio(frame, new Rect(0, 0, 100, 100), (140, 100, 180), (175, 255, 255));
            Assert.True(ratio > 0.15 && ratio < 0.3, $"粉色带占比异常: {ratio}");

            // 单通道帧没有色相，直接返回 0 而不是抛异常
            using var gray = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(255));
            Assert.Equal(0, ColorMatcher.HsvRatio(gray, new Rect(0, 0, 20, 20), (140, 100, 180), (175, 255, 255)));
        }

        [Fact]
        public void BrightRatioInMask_ShouldOnlyCountInsideMask()
        {
            using var frame = new Mat(20, 20, MatType.CV_8UC3, new Scalar(255, 255, 255));
            using var mask = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));
            Cv2.Rectangle(mask, new Rect(0, 0, 20, 10), Scalar.All(255), -1); // 只上半有効

            // 全白帧，但遮罩只覆盖一半 → 占比 1.0（分母是遮罩像素）
            Assert.Equal(1.0, ColorMatcher.BrightRatioInMask(frame, new Rect(0, 0, 20, 20), 200, mask), 2);

            Cv2.Rectangle(frame, new Rect(0, 0, 20, 10), new Scalar(0, 0, 0), -1); // 遮罩内全黑
            Assert.Equal(0.0, ColorMatcher.BrightRatioInMask(frame, new Rect(0, 0, 20, 20), 200, mask), 2);
        }
    }
}