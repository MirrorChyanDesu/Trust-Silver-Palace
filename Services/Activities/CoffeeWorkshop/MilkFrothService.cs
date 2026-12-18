using System;
using System.Collections.Generic;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Activity;
using TrustSP.Models.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>打发判读结果（一次取帧的结论）。</summary>
    public struct FrothReading
    {
        public bool JudgeFound;      // 判断区里有 efcf8a 色带
        public int JudgeY1, JudgeY2; // 色带 y 区间
        public bool PointerFound;    // 指针区里有 fff5c4 指针
        public int PointerY1, PointerY2;
        public bool Overlap;         // 两条色带 y 区间重合 = 到位
        public readonly bool BarVisible => JudgeFound && PointerFound;
    }

    /// <summary>
    /// 牛奶打发(Step4)判据——按用户实机标定，不走 huohou 判定条（打发条和控火条不是同一套 UI，复用会误判）：
    ///   · 判断区 (1260,285,1294,777) 里的 efcf8a 色带 = 目标；
    ///   · 指针区 (1215,287,1279,785) 里的 fff5c4 指针 = 当前值；
    ///   · 两条色带的 y 区间重合 → 按一次空格（"打一下"，不是按住）；
    ///   · nextCustomerRect (1434,140,1519,193) 匹配到 CoffeeBean = 下一位客人，本单结束。
    /// </summary>
    public sealed class MilkFrothService
    {
        private readonly ILogService _log;
        private readonly TemplateLoader _templates;

        public MilkFrothService(ILogService log, TemplateLoader templates)
        {
            _log = log;
            _templates = templates;
        }

        private void Debug(string m) => _log.LogDebug("[服务员区] " + m);

        /// <summary>读判定条：返回两条色带的存在性与 y 区间，以及是否重合。找色统一走 ColorMatcher。</summary>
        public FrothReading Read(Mat frame)
        {
            var r = new FrothReading();
            var cfg = RoiCatalog.Roi.Froth;
            if (frame == null || frame.Empty() || cfg == null || cfg.JudgeRect == null || cfg.JudgeRect.Length < 4) return r;

            int tol = Math.Max(0, cfg.ColorTolerance);
            int minPx = Math.Max(1, cfg.MinPixels);

            int jc = ColorMatcher.FindRegion(frame, ToRect(cfg.JudgeRect), cfg.JudgeColor, tol, out var jbox);
            if (jc >= minPx) { r.JudgeFound = true; r.JudgeY1 = jbox.Y; r.JudgeY2 = jbox.Bottom - 1; }

            int pc = ColorMatcher.FindRegion(frame, ToRect(cfg.PointerRect), cfg.PointerColor, tol, out var pbox);
            if (pc >= minPx) { r.PointerFound = true; r.PointerY1 = pbox.Y; r.PointerY2 = pbox.Bottom - 1; }

            if (r.JudgeFound && r.PointerFound)
                r.Overlap = r.PointerY1 <= r.JudgeY2 && r.JudgeY1 <= r.PointerY2;

            return r;
        }

        /// <summary>[x1,y1,x2,y2] → Rect。</summary>
        private static Rect ToRect(int[] r) => new Rect(r[0], r[1], Math.Max(0, r[2] - r[0]), Math.Max(0, r[3] - r[1]));

        /// <summary>nextCustomerRect 里是否出现 CoffeeBean（连续调用由调用方做多帧确认）。</summary>
        public bool NextCustomerVisible(Mat frame, double? thresholdOverride = null)
        {
            var cfg = RoiCatalog.Roi.Froth;
            if (frame == null || frame.Empty() || cfg == null) return false;
            var rect = cfg.NextCustomerRect;
            if (rect == null || rect.Length < 4) return false;

            string key = string.IsNullOrWhiteSpace(cfg.NextCustomerTemplate) ? "CoffeeBean" : cfg.NextCustomerTemplate;
            var tpls = _templates.Get(key);
            if (tpls.Count == 0)
            {
                Debug($"[打发] 下一位客人模板 {key} 未加载（go/ 目录）→ 跳过该判据");
                return false;
            }

            double thr = thresholdOverride ?? (cfg.NextCustomerThreshold > 0 ? cfg.NextCustomerThreshold : 0.70);

            // 搜索窗按标定框外扩 12px，容一点位移；找图统一走项目封装的 ImageMatcher。
            const int pad = 12;
            var roi = new Rect(
                Math.Max(0, rect[0] - pad), Math.Max(0, rect[1] - pad),
                Math.Min(frame.Width, rect[2] + pad) - Math.Max(0, rect[0] - pad),
                Math.Min(frame.Height, rect[3] + pad) - Math.Max(0, rect[1] - pad));
            if (roi.Width < 8 || roi.Height < 8) return false;

            bool hit = ImageMatcher.MatchMulti(frame, new List<Mat>(tpls), roi, 1.0, thr, out _, out double score);
            if (hit) Debug($"[打发] 下一位客人：{key} 命中 {score:F3} ≥ {thr:F2}");
            return hit;
        }
    }
}
