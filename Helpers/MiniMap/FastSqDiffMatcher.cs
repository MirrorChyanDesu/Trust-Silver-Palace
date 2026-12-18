using OpenCvSharp;
using System;
using System.Linq;

namespace TrustSP.Helpers.MiniMap
{
    /// <summary>
    /// 快速平方差模板匹配器。
    ///
    /// 原理：把 SqDiff 展开成互相关形式，用 MatchTemplate(CCOrr) 做卷积：
    ///     Σ(I(x) - T(x))² = ΣI² - 2ΣI·T + ΣT²
    ///   - ΣI²    → 源图平方与遮罩做 CCorr（预计算一次）
    ///   - ΣI·T   → 源图与遮罩模板做 CCorr
    ///   - ΣT²    → 模板常数量
    /// 比直接 TM_SQDIFF 快，且支持遮罩。
    /// </summary>
    public class FastSqDiffMatcher : IDisposable
    {
        /// <summary>允许的最小模板边长（构造时仅用于校验，实际匹配尺寸由调用方决定）。</summary>
        public const int MinTemplateSide = 8;

        public readonly Mat[] Source;
        private readonly Mat[] _sourceSq;

        /// <summary>初始化匹配器（源图会被预先平方，构造时算一次）。</summary>
        /// <param name="source">源图像（大地图）</param>
        /// <param name="templateSize">模板尺寸（用于校验）</param>
        public FastSqDiffMatcher(Mat source, OpenCvSharp.Size templateSize)
        {
            if (source.Empty())
                throw new Exception("源图像为空");
            if (templateSize.Width > source.Width || templateSize.Height > source.Height)
                throw new Exception("模板图尺寸超过源图片尺寸");
            if (source.Channels() != 1)
                throw new Exception("源图像必须是单通道灰度图");

            // ⚠️ Split() 返回父 Mat 的视图，父 Mat 释放后子 Mat 悬空 → AccessViolationException。
            //    这里 Clone 成独立内存，避免生命周期耦合。
            var srcViews = source.Split();
            Source = new Mat[srcViews.Length];
            for (int i = 0; i < srcViews.Length; i++) Source[i] = srcViews[i].Clone();

            using Mat sourceF = new Mat();
            source.ConvertTo(sourceF, MatType.CV_32F);
            Cv2.Multiply(sourceF, sourceF, sourceF);

            var sqViews = sourceF.Split();
            _sourceSq = new Mat[sqViews.Length];
            for (int i = 0; i < sqViews.Length; i++) _sourceSq[i] = sqViews[i].Clone();

            foreach (var v in srcViews) v.Dispose();
            foreach (var v in sqViews) v.Dispose();
        }

        /// <summary>全图匹配。</summary>
        public (Point Loc, double Val) Match(Mat[] maskedTemplates, Mat maskF)
            => Match(Source, _sourceSq, maskedTemplates, maskF);

        /// <summary>指定区域匹配（局部搜索用）。</summary>
        public (Point Loc, double Val) Match(Mat[] maskedTemplates, Mat maskF, Rect rect, int[]? channels = null)
        {
            // SubMat 是源 Mat 的视图，作用域内有效；用完必须 Dispose 释放视图对象本身
            var sourceViews = GetRegionViews(Source, rect);
            var sourceSqViews = GetRegionViews(_sourceSq, rect);
            try
            {
                var sourceRoi = SelectMatsByIndex(sourceViews, channels);
                var sourceSqRoi = SelectMatsByIndex(sourceSqViews, channels);
                var maskedTemplatesSelect = SelectMatsByIndex(maskedTemplates, channels);
                return Match(sourceRoi, sourceSqRoi, maskedTemplatesSelect, maskF);
            }
            finally
            {
                foreach (var v in sourceViews) v.Dispose();
                foreach (var v in sourceSqViews) v.Dispose();
            }
        }

        private (Point Loc, double Val) Match(Mat[] source, Mat[] sourceSq, Mat[] maskedTemplates, Mat maskF)
        {
            var n = source.Length;
            if (maskedTemplates.Length != n)
                throw new Exception($"模板图通道数 {maskedTemplates.Length} 与源图像通道数 {n} 不匹配");

            using var crossCorr = new Mat();
            using var temp = new Mat();

            // Σ I·T
            Cv2.MatchTemplate(source[0], maskedTemplates[0], crossCorr, TemplateMatchModes.CCorr);
            for (var i = 1; i < n; i++)
            {
                Cv2.MatchTemplate(source[i], maskedTemplates[i], temp, TemplateMatchModes.CCorr);
                Cv2.Add(crossCorr, temp, crossCorr);
            }
            Cv2.Multiply(crossCorr, -2, crossCorr);

            // Σ I²（与遮罩加权）
            for (var i = 0; i < n; i++)
            {
                Cv2.MatchTemplate(sourceSq[i], maskF, temp, TemplateMatchModes.CCorr);
                Cv2.Add(crossCorr, temp, crossCorr);
            }

            Cv2.MinMaxLoc(crossCorr, out var minVal, out _, out var minLoc, out _);
            return (minLoc, minVal);
        }

        /// <summary>模板预处理：应用遮罩 + 生成浮点遮罩。</summary>
        /// <param name="template">模板图</param>
        /// <param name="mask">遮罩（CV_8UC1，尺寸与模板相同）</param>
        public static (Mat[] maskedTemplates, Mat maskF) PreProcess(Mat template, Mat mask)
        {
            if (mask.Type() != MatType.CV_8UC1)
                throw new Exception("遮罩格式不对");
            if (template.Size() != mask.Size())
                throw new Exception("模板图与遮罩尺寸不匹配");

            var maskF = new Mat();
            mask.ConvertTo(maskF, MatType.CV_32F);
            Cv2.Normalize(maskF, maskF, 0, 1, NormTypes.MinMax);

            // ⚠️ Split() 返回的是父 Mat 的视图（共享数据指针），
            //    父 Mat 一旦 Dispose，子 Mat 就悬空 → AccessViolationException。
            //    这里必须对每个通道 Clone 成独立数据后再释放父 Mat。
            using (var maskedTemplate = new Mat(template.Size(), template.Type(), Scalar.All(0)))
            {
                Cv2.BitwiseAnd(template, template, maskedTemplate, mask);
                var views = maskedTemplate.Split();
                var maskedTemplates = new Mat[views.Length];
                for (int i = 0; i < views.Length; i++)
                {
                    maskedTemplates[i] = views[i].Clone();
                    views[i].Dispose();
                }
                return (maskedTemplates, maskF);
            }
        }

        public static double GetTplSumSq(Mat[] maskedTemplates, int[]? channels = null)
            => SelectMatsByIndex(maskedTemplates, channels).Sum(maskedTpl => Cv2.Norm(maskedTpl, NormTypes.L2SQR));

        public static Mat[] SelectMatsByIndex(Mat[] matArray, int[]? channels = null)
            => channels?.Where(index => index >= 0 && index < matArray.Length)
                       .Select(index => matArray[index])
                       .ToArray()
               ?? matArray;

        public static Mat[] GetRegionViews(Mat[] images, Rect rect)
            => images.Select(img => img.SubMat(rect)).ToArray();

        public void Dispose()
        {
            foreach (var img in Source) img.Dispose();
            foreach (var img in _sourceSq) img.Dispose();
        }
    }
}
