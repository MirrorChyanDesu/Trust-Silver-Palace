using OpenCvSharp;
using System;
using TrustSP.Helpers;

namespace TrustSP.Services
{
    /// <summary>
    /// 钓鱼控条颜色分析器（只在传入的 ROI 切片内查找）。
    /// 找色本身不再自己实现，统一调 Helpers/Imaging/ColorMatcher（InRange + 并集包围盒）。
    /// </summary>
    public class FishingRoiAnalyzer
    {
        // 区域 A（绿条）：RGB #2fd5b4 -> BGR (180, 213, 47)
        private static readonly (int B, int G, int R) ColorA = (180, 213, 47);
        // 区域 B（黄指针）：RGB #fef495 -> BGR (149, 244, 254)
        private static readonly (int B, int G, int R) ColorB = (149, 244, 254);

        // 容差值 (参考 Python 里的 30)
        private const int ColorTolerance = 30;
        private const int MinPixels = 5;

        public class ColorRectResult
        {
            public int PixelCount { get; set; }
            public Rect? Rect { get; set; } // 全图绝对坐标
            public int CenterX => Rect.HasValue ? Rect.Value.X + Rect.Value.Width / 2 : -1;
        }

        /// <summary>
        /// 分析传入的 ROI 切片，返回其在全图里的绝对坐标。
        /// </summary>
        public (ColorRectResult a, ColorRectResult b) Analyze(Mat roiMat, int offsetX, int offsetY)
        {
            var resultA = new ColorRectResult();
            var resultB = new ColorRectResult();

            if (roiMat == null || roiMat.Empty()) return (resultA, resultB);

            // 1. 找区域 A
            resultA = DetectColor(roiMat, ColorA, offsetX, offsetY);

            // 2. 找区域 B
            resultB = DetectColor(roiMat, ColorB, offsetX, offsetY);

            return (resultA, resultB);
        }

        private ColorRectResult DetectColor(Mat roiMat, (int B, int G, int R) targetBgr, int offsetX, int offsetY)
        {
            var result = new ColorRectResult();
            var full = new Rect(0, 0, roiMat.Width, roiMat.Height);

            int count = ColorMatcher.FindRegion(roiMat, full, targetBgr, ColorTolerance, out var bbox);
            result.PixelCount = count;
            if (count < MinPixels || bbox.Width <= 0 || bbox.Height <= 0) return result;

            // 转成全图绝对坐标（绿条/黄指针可能被水波纹打断，ColorMatcher 已取所有命中点的并集）
            result.Rect = new Rect(bbox.X + offsetX, bbox.Y + offsetY, bbox.Width, bbox.Height);
            return result;
        }
    }
}