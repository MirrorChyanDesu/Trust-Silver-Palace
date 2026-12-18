using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCvSharp;

namespace TrustSP.Helpers
{
    /// <summary>
    /// 通用「找色」封装（与 ImageMatcher 找图并列，统一放在 Helpers/Imaging）。
    ///
    /// 做三件事，全部只读传入的帧、自己不开截图：
    ///   1) FindRegion —— 区域内找某颜色，返回命中像素数 + 所有命中点的并集包围盒（色带被高光/波纹打断也能合成一条）；
    ///   2) Exists / Ratio —— 只要"在不在"或"占比多少"的轻量判断；
    ///   3) Compare —— 单点比色（最快，适合"按钮亮没亮"这种一次判定的场景）。
    ///
    /// 实现走 OpenCV 标准路子：逐通道 InRange 出二值掩膜 → CountNonZero 计数 → FindContours 取并集包围盒。
    /// 颜色统一用 "#RRGGBB"/"RRGGBB"（RGB 顺序，和取色工具一致），内部转 BGR 再比。
    /// </summary>
    public static class ColorMatcher
    {
        /// <summary>"RRGGBB"/"#RRGGBB" → (B,G,R)。格式不合法返回 null。</summary>
        public static (int B, int G, int R)? TryParseBgr(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            string h = hex.Trim().TrimStart('#');
            if (h.Length != 6) return null;
            if (!int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return null;
            int r = (v >> 16) & 0xFF, g = (v >> 8) & 0xFF, b = v & 0xFF;
            return (b, g, r);
        }

        /// <summary>同 TryParseBgr，但格式错误直接抛异常（用于启动期配置校验）。</summary>
        public static (int B, int G, int R) ParseBgr(string hex)
            => TryParseBgr(hex) ?? throw new ArgumentException($"颜色格式应为 RRGGBB/#RRGGBB：{hex}");

        /// <summary>颜色字符串版：区域内找色，返回命中像素数与并集包围盒（帧绝对坐标）。</summary>
        public static int FindRegion(Mat frame, Rect roi, string hex, int tolerance, out Rect bbox)
            => FindRegion(frame, roi, ParseBgr(hex), tolerance, out bbox);

        /// <summary>
        /// 区域内找色。返回命中像素数；bbox = 所有命中像素的并集包围盒（帧绝对坐标，没命中时为 Empty）。
        /// 默认逐通道容差比对（InRange），对压缩噪点比"欧氏距离单点"更宽容，适合色带/色块。
        /// </summary>
        public static int FindRegion(Mat frame, Rect roi, (int B, int G, int R) bgr, int tolerance, out Rect bbox)
        {
            bbox = new Rect(0, 0, 0, 0);
            if (frame == null || frame.Empty()) return 0;

            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            int tol = Math.Max(0, tolerance);
            var lower = new Scalar(Math.Max(0, bgr.B - tol), Math.Max(0, bgr.G - tol), Math.Max(0, bgr.R - tol));
            var upper = new Scalar(Math.Min(255, bgr.B + tol), Math.Min(255, bgr.G + tol), Math.Min(255, bgr.R + tol));

            using var mask = new Mat();
            Cv2.InRange(bgrMat, lower, upper, mask);
            int count = Cv2.CountNonZero(mask);
            if (count == 0) return 0;

            Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            if (contours != null)
            {
                foreach (var contour in contours)
                {
                    var bb = Cv2.BoundingRect(contour);
                    if (bb.X < minX) minX = bb.X;
                    if (bb.Y < minY) minY = bb.Y;
                    if (bb.Right > maxX) maxX = bb.Right;
                    if (bb.Bottom > maxY) maxY = bb.Bottom;
                }
            }
            if (minX != int.MaxValue)
                bbox = new Rect(area.X + minX, area.Y + minY, maxX - minX, maxY - minY);
            return count;
        }

        /// <summary>区域内是否出现该颜色（≥minPixels 才算出现，用来滤掉零星噪点）。</summary>
        public static bool Exists(Mat frame, Rect roi, string hex, int tolerance, int minPixels = 1)
        {
            int n = FindRegion(frame, roi, hex, tolerance, out _);
            return n >= Math.Max(1, minPixels);
        }

        /// <summary>该颜色在区域内占的像素比例（0~1）。ROI 无效返回 0。</summary>
        public static double Ratio(Mat frame, Rect roi, string hex, int tolerance)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;
            int n = FindRegion(frame, roi, hex, tolerance, out _);
            return (double)n / (area.Width * area.Height);
        }

        /// <summary>同上，颜色用 BGR 三元组（调用方已解析好时用，省一次字符串解析）。</summary>
        public static double Ratio(Mat frame, Rect roi, (int B, int G, int R) bgr, int tolerance)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;
            int n = FindRegion(frame, roi, bgr, tolerance, out _);
            return (double)n / (area.Width * area.Height);
        }

        /// <summary>整幅 Mat 里该颜色的占比（调用方已经裁好小块时用，避免再传一次 frame+rect）。</summary>
        public static double Ratio(Mat mat, (int B, int G, int R) bgr, int tolerance)
        {
            if (mat == null || mat.Empty()) return 0;
            var full = new Rect(0, 0, mat.Width, mat.Height);
            int n = FindRegion(mat, full, bgr, tolerance, out _);
            return (double)n / Math.Max(1, full.Width * full.Height);
        }

        /// <summary>
        /// 欧氏距离版占比（单点 color 距离 ≤ tolerance 才算命中）。
        /// 和默认的"逐通道 InRange"不同：这里对整体色偏更严格，适合纯色血条这类单色块。
        /// </summary>
        public static double RatioNear(Mat frame, Rect roi, string hex, int tolerance)
        {
            if (frame == null || frame.Empty()) return 0;
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;

            var target = ParseBgr(hex);
            int tol2 = Math.Max(0, tolerance) * Math.Max(0, tolerance);

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            int rows = bgrMat.Rows, cols = bgrMat.Cols;
            long hit = 0;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var p = bgrMat.At<Vec3b>(y, x);
                    int db = p.Item0 - target.B, dg = p.Item1 - target.G, dr = p.Item2 - target.R;
                    if (dr * dr + dg * dg + db * db <= tol2) hit++;
                }
            }
            return (double)hit / Math.Max(1, rows * cols);
        }

        /// <summary>
        /// 暖色占比：统计 R−B &gt; warmGap 的像素比例。红/橙渐变血条一次全覆盖，
        /// 深蓝空槽与白色描边天然排除（不属于单色，所以单独一个方法而不是塞进 Ratio）。
        /// </summary>
        public static double WarmRatio(Mat frame, Rect roi, int warmGap = 40)
        {
            if (frame == null || frame.Empty()) return 0;
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            int rows = bgrMat.Rows, cols = bgrMat.Cols;
            long hit = 0;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var p = bgrMat.At<Vec3b>(y, x);
                    if (p.Item2 - p.Item0 > warmGap) hit++;
                }
            }
            return (double)hit / Math.Max(1, rows * cols);
        }

        /// <summary>
        /// 区域内找"第一个"该颜色的像素（从上到下、从左到右），命中返回 true 并给出坐标。
        /// 适合"点到发光标记就往那点"的场景；要判断整块色带用 FindRegion。
        /// </summary>
        public static bool TryFindFirst(Mat frame, Rect roi, string hex, int tolerance, out Point hit)
        {
            hit = default;
            if (frame == null || frame.Empty()) return false;
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return false;

            var target = ParseBgr(hex);
            int tol2 = Math.Max(0, tolerance) * Math.Max(0, tolerance);

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            int rows = bgrMat.Rows, cols = bgrMat.Cols;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var p = bgrMat.At<Vec3b>(y, x);
                    int db = p.Item0 - target.B, dg = p.Item1 - target.G, dr = p.Item2 - target.R;
                    if (dr * dr + dg * dg + db * db <= tol2)
                    {
                        hit = new Point(area.X + x, area.Y + y);
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>取单像素颜色的 "#RRGGBB"（越界返回空串）。</summary>
        public static string PixelHex(Mat frame, int x, int y)
        {
            if (frame == null || frame.Empty()) return "";
            if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return "";

            using var crop = new Mat(frame, new Rect(x, y, 1, 1));
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            var p = bgrMat.At<Vec3b>(0, 0);
            return $"#{p.Item2:X2}{p.Item1:X2}{p.Item0:X2}";
        }

        /// <summary>灰度阈值以上的像素占比（白圈/亮灯这类"不看具体色只看亮度"的回执用）。</summary>
        public static double BrightRatio(Mat frame, Rect roi, int grayThreshold)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;

            using var crop = new Mat(frame, area);
            using var gray = new Mat();
            if (crop.Channels() > 1) Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
            else crop.CopyTo(gray);

            using var mask = new Mat();
            Cv2.Threshold(gray, mask, Math.Clamp(grayThreshold, 0, 255), 255, ThresholdTypes.Binary);
            int n = Cv2.CountNonZero(mask);
            return (double)n / (area.Width * area.Height);
        }

        /// <summary>单点比色（欧氏距离 ≤ tolerance）。坐标越界返回 false。</summary>
        public static bool Compare(Mat frame, int x, int y, string hex, int tolerance)
        {
            if (frame == null || frame.Empty()) return false;
            if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return false;
            var target = ParseBgr(hex);

            using var crop = new Mat(frame, new Rect(x, y, 1, 1));
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            var p = bgrMat.At<Vec3b>(0, 0);
            int db = p.Item0 - target.B, dg = p.Item1 - target.G, dr = p.Item2 - target.R;
            int tol = Math.Max(0, tolerance);
            return dr * dr + dg * dg + db * db <= tol * tol;
        }

        /// <summary>生成颜色掩膜（需要自己再做形态学/轮廓处理时用）。调用方负责 Dispose。</summary>
        public static Mat CreateMask(Mat frame, Rect roi, string hex, int tolerance)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            var mask = new Mat(Math.Max(1, area.Height), Math.Max(1, area.Width), MatType.CV_8UC1, Scalar.Black);
            if (area.Width <= 0 || area.Height <= 0) return mask;

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.GRAY2BGR);
            else crop.CopyTo(bgrMat);

            var c = ParseBgr(hex);
            int tol = Math.Max(0, tolerance);
            var lower = new Scalar(Math.Max(0, c.B - tol), Math.Max(0, c.G - tol), Math.Max(0, c.R - tol));
            var upper = new Scalar(Math.Min(255, c.B + tol), Math.Min(255, c.G + tol), Math.Min(255, c.R + tol));
            Cv2.InRange(bgrMat, lower, upper, mask);
            return mask;
        }

        // ══════════ HSV 区间版（金色环、粉色气泡这类"按色相判"的场景用） ══════════

        /// <summary>
        /// 生成 HSV 区间掩膜（OpenCV 口径：H 0~180，S/V 0~255）。
        /// 单通道源帧没有色彩信息，返回全黑掩膜。调用方负责 Dispose 返回的 Mat。
        /// </summary>
        public static Mat CreateHsvMask(Mat frame, Rect roi, (int H, int S, int V) low, (int H, int S, int V) high)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            var mask = new Mat(Math.Max(1, area.Height), Math.Max(1, area.Width), MatType.CV_8UC1, Scalar.Black);
            if (frame == null || frame.Empty() || area.Width <= 0 || area.Height <= 0) return mask;

            using var crop = new Mat(frame, area);
            using var bgrMat = new Mat();
            if (crop.Channels() == 4) Cv2.CvtColor(crop, bgrMat, ColorConversionCodes.BGRA2BGR);
            else if (crop.Channels() == 1) return mask;   // 灰度帧无色彩，直接全黑
            else crop.CopyTo(bgrMat);

            using var hsv = new Mat();
            Cv2.CvtColor(bgrMat, hsv, ColorConversionCodes.BGR2HSV);
            Cv2.InRange(hsv,
                new Scalar(Clamp255(low.H), Clamp255(low.S), Clamp255(low.V)),
                new Scalar(Clamp255(high.H), Clamp255(high.S), Clamp255(high.V)),
                mask);
            return mask;
        }

        /// <summary>HSV 区间占比（0~1）。单通道源帧或 ROI 无效返回 0。</summary>
        public static double HsvRatio(Mat frame, Rect roi, (int H, int S, int V) low, (int H, int S, int V) high)
        {
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (frame == null || frame.Empty() || area.Width <= 0 || area.Height <= 0) return 0;
            if (frame.Channels() == 1) return 0;

            using var mask = CreateHsvMask(frame, area, low, high);
            return (double)Cv2.CountNonZero(mask) / (area.Width * area.Height);
        }

        /// <summary>
        /// 遮罩内"亮像素"占比（白环/亮灯这类判满用）：先灰度阈值，再与 mask 求交，
        /// 分母是 mask 的有效像素数。mask 尺寸必须与 roi 一致。
        /// </summary>
        public static double BrightRatioInMask(Mat frame, Rect roi, int grayThreshold, Mat mask)
        {
            if (frame == null || frame.Empty() || mask == null || mask.Empty()) return 0;
            var area = roi.Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;

            using var crop = new Mat(frame, area);
            using var gray = new Mat();
            if (crop.Channels() > 1) Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
            else crop.CopyTo(gray);

            using var bright = new Mat();
            Cv2.Threshold(gray, bright, Math.Clamp(grayThreshold, 0, 255), 255, ThresholdTypes.Binary);

            using var binaryMask = new Mat();
            Cv2.Threshold(mask, binaryMask, 0, 255, ThresholdTypes.Binary);

            int total = Cv2.CountNonZero(binaryMask);
            if (total <= 0) return 0;

            Cv2.BitwiseAnd(bright, binaryMask, bright);
            return (double)Cv2.CountNonZero(bright) / total;
        }

        private static int Clamp255(int v) => v < 0 ? 0 : (v > 255 ? 255 : v);
    }
}