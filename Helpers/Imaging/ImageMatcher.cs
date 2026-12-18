using OpenCvSharp;
using System;
using System.Collections.Generic;

namespace TrustSP.Helpers
{
    public static class ImageMatcher
    {
        // 原有的单模板匹配（作为快捷调用）
        public static bool Match(Mat originalMat, Mat template, Rect roi, double scale, double threshold, out Rect matchedRect)
        {
            return MatchMulti(originalMat, new List<Mat> { template }, roi, scale, threshold, out matchedRect);
        }

        // 多模板匹配（只转一次原图灰度，遍历所有模板找最高分）
        public static bool MatchMulti(Mat originalMat, List<Mat> templates, Rect roi, double scale, double threshold, out Rect matchedRect)
        {
            return MatchMulti(originalMat, templates, roi, scale, threshold, out matchedRect, out _);
        }

        /// <summary>
        /// 多模板匹配 + 返回最佳得分（不过阈也返回分数，便于日志/多尺度比较）。
        /// scale：模板缩放系数（≠1 时对模板做 Resize，用来兼容"模板是 UI 源资产、实机尺寸不同"的情况）。
        /// 返回值只表示"有没有匹配上"（阈值为 double.NegativeInfinity 时恒为 true），是否达标看 score/threshold。
        /// </summary>
        public static bool MatchMulti(Mat originalMat, List<Mat> templates, Rect roi, double scale, double threshold,
                                      out Rect matchedRect, out double score)
        {
            matchedRect = new Rect();
            score = 0;
            if (templates == null || templates.Count == 0) return false;

            try
            {
                // 1. 裁剪原图 ROI 并转一次灰度（无论多少模板，原图只转1次）
                Rect actualRoi = roi.Intersect(new Rect(0, 0, originalMat.Width, originalMat.Height));
                if (actualRoi.Width <= 0 || actualRoi.Height <= 0) return false;

                using var roiMat = new Mat(originalMat, actualRoi);

                // 不使用外部扩展方法，直接原生转换，防止编译报错
                using var grayRoi = new Mat();
                if (roiMat.Channels() > 1)
                    Cv2.CvtColor(roiMat, grayRoi, ColorConversionCodes.BGR2GRAY);
                else
                    roiMat.CopyTo(grayRoi);

                double highestScore = -1;
                Rect bestMatchRect = new Rect();
                bool found = false;

                bool needScale = Math.Abs(scale - 1.0) > 0.001;

                // 2. 遍历所有模板
                foreach (var template in templates)
                {
                    if (template == null || template.Empty()) continue;

                    // 直接使用原模板，不做任何 ToGray() 转换！
                    // （因为你的图集在加载时已经是灰度图，这里直接拿来匹配，0 开销）
                    // scale≠1 才 Resize（多尺度找图用），scale=1 走零开销直连。
                    Mat useTpl = template;
                    Mat? scaled = null;
                    try
                    {
                        if (needScale)
                        {
                            int tw = (int)Math.Round(template.Width * scale);
                            int th = (int)Math.Round(template.Height * scale);
                            if (tw < 8 || th < 8) continue;
                            scaled = new Mat();
                            Cv2.Resize(template, scaled, new OpenCvSharp.Size(tw, th), 0, 0, InterpolationFlags.Area);
                            useTpl = scaled;
                        }

                        if (useTpl.Width > grayRoi.Width || useTpl.Height > grayRoi.Height) continue;

                        using var result = new Mat();
                        Cv2.MatchTemplate(grayRoi, useTpl, result, TemplateMatchModes.CCoeffNormed);
                        Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);

                        // 不立刻 return，而是记录最高分！
                        if (maxVal > highestScore)
                        {
                            highestScore = maxVal;
                            bestMatchRect = new Rect(actualRoi.X + maxLoc.X, actualRoi.Y + maxLoc.Y, useTpl.Width, useTpl.Height);
                            found = true;
                        }
                    }
                    finally
                    {
                        scaled?.Dispose();
                    }
                }

                // 3. 遍历结束后，统一判断最高分是否达标
                if (found)
                {
                    score = highestScore;
                    if (highestScore >= threshold)
                    {
                        matchedRect = bestMatchRect;
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ImageMatcher Error: {ex.Message}");
            }
            return false;
        }
    }
}