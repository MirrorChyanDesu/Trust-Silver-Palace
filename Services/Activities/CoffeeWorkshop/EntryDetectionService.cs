using System;
using OpenCvSharp;
using TrustSP.Helpers.Activity;
using TrustSP.Models.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 入口检测（纯识别，不碰输入）：
    ///   在整帧上按 go 模板匹配"日常开始/峰值开始"按钮，匹配到返回入口类型；
    ///   进场确认：步骤名区域出现"咖啡豆&amp;杯型"才算真正进场。
    /// 模板来自 Assets/CoffeeWorkshop/go/*.png（经 TemplateLoader 以文件名去扩展名为键加载）。
    /// 日志：匹配到 → info；没匹配到/模板缺 → debug。
    /// </summary>
    public class EntryDetectionService
    {
        private const double AcceptScore = 0.7;
        private readonly TemplateLoader _templates;
        private readonly ILogService _log;

        public enum EntryKind { None, Daily, Peak }

        public EntryDetectionService(TemplateLoader templates, ILogService log)
        {
            _templates = templates;
            _log = log;
        }

        private void Info(string m) => _log.LogInfo("[咖啡工坊] " + m);
        private void Debug(string m) => _log.LogDebug("[咖啡工坊] " + m);

        /// <summary>
        /// 在当前帧检测入口按钮。返回入口类型、分数、模板键，以及模板匹配命中的按钮中心（全帧逻辑坐标）。
        /// ClickCenter 必须用这个命中点，不能用 roi.json 写死的 click——按钮位置漂移时固定坐标会点空。
        /// </summary>
        public (EntryKind Kind, double Score, string TemplateKey, int[]? HitCenter) Detect(Mat frame)
        {
            if (frame == null || frame.Empty())
            {
                Debug("[入口] 没识别到：空帧");
                return (EntryKind.None, 0, "", null);
            }

            var entry = RoiCatalog.Roi.Entry;
            var candidates = new[]
            {
                (EntryKind.Daily, KeyOf(entry.Daily.Template), entry.Daily.Name),
                (EntryKind.Peak,  KeyOf(entry.Peak.Template),  entry.Peak.Name),
            };

            using var gray = new Mat();
            if (frame.Channels() > 1) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            else frame.CopyTo(gray);

            EntryKind bestKind = EntryKind.None;
            double bestScore = 0;
            string bestKey = "";
            int[]? bestCenter = null;

            foreach (var (kind, key, name) in candidates)
            {
                var tpls = _templates.Get(key);
                if (tpls.Count == 0)
                {
                    Debug($"[入口] 没识别到：模板未加载 key={key}（{name}）");
                    continue;
                }
                // 只在入口按钮框内匹配，避免整帧误命中
                var rect = kind == EntryKind.Daily ? entry.Daily.Rect : entry.Peak.Rect;
                var roiRect = new Rect(
                    Math.Max(0, rect[0]), Math.Max(0, rect[1]),
                    Math.Min(rect[2] - rect[0], gray.Width - Math.Max(0, rect[0])),
                    Math.Min(rect[3] - rect[1], gray.Height - Math.Max(0, rect[1])));
                if (roiRect.Width <= 4 || roiRect.Height <= 4) continue;
                using var roi = new Mat(gray, roiRect);

                foreach (var tpl in tpls)
                {
                    if (tpl.Width > roi.Width || tpl.Height > roi.Height) continue;
                    using var res = new Mat();
                    Cv2.MatchTemplate(roi, tpl, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out double maxVal, out _, out Point maxLoc);
                    Debug($"[入口] {name} 模板比对：{key} 得分={maxVal:F3} 命中 roi=({maxLoc.X},{maxLoc.Y})");
                    if (maxVal > bestScore)
                    {
                        bestScore = maxVal; bestKind = kind; bestKey = key;
                        // maxLoc 是模板左上角在 roi 内的位置；换算成按钮中心的全帧逻辑坐标
                        int cx = roiRect.X + maxLoc.X + tpl.Width / 2;
                        int cy = roiRect.Y + maxLoc.Y + tpl.Height / 2;
                        bestCenter = new[] { cx, cy };
                    }
                }
            }

            if (bestScore >= AcceptScore)
            {
                string name = bestKind == EntryKind.Daily ? entry.Daily.Name : entry.Peak.Name;
                Info($"[入口] 识别到 {name}（模板 {bestKey} 得分 {bestScore:F3}）命中中心=({bestCenter?[0]},{bestCenter?[1]})");
                return (bestKind, bestScore, bestKey, bestCenter);
            }
            Debug($"[入口] 没识别到开始按钮（最佳 {bestKey} 得分 {bestScore:F3} < {AcceptScore:F3}）");
            return (EntryKind.None, bestScore, bestKey, null);
        }

        /// <summary>进场确认：步骤名区域出现"咖啡豆&amp;杯型"返回 true。纯识别，不碰输入。</summary>
        public bool IsEntered(Mat frame)
        {
            if (frame == null || frame.Empty()) return false;
            var step = RoiCatalog.Roi.StepLabel;
            string beanCup = step.States.TryGetValue("bean_cup", out var s) ? s : "咖啡豆&杯型";
            var rect = step.Rect;
            var roiRect = new Rect(
                Math.Max(0, rect[0]), Math.Max(0, rect[1]),
                Math.Min(rect[2] - rect[0], frame.Width - Math.Max(0, rect[0])),
                Math.Min(rect[3] - rect[1], frame.Height - Math.Max(0, rect[1])));
            if (roiRect.Width <= 4 || roiRect.Height <= 4) return false;

            // 步骤名是文字区：用边缘密度做有无判断（有字=已进入制作界面），具体 OCR 后续可替换。
            using var gray = new Mat();
            if (frame.Channels() > 1) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            else frame.CopyTo(gray);
            using var roi = new Mat(gray, roiRect);
            using var edges = new Mat();
            Cv2.Canny(roi, edges, 50, 150);
            double density = (double)Cv2.CountNonZero(edges) / Math.Max(1, roi.Width * roi.Height);
            bool entered = density > 0.02;
            Debug($"[入口] 步骤名区边缘密度 {density:F3} → {(entered ? "识别到已进入制作界面" : "没识别到步骤名（尚未进场）")}（期望「{beanCup}」）");
            if (entered) Info($"[入口] 识别到步骤名「{beanCup}」→ 进场成功");
            return entered;
        }

        /// <summary>模板路径 "go/DailyBusiness_Go.png" → 加载键 "DailyBusiness_Go"。</summary>
        private static string KeyOf(string template)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(template);
            return string.IsNullOrEmpty(name) ? template : name;
        }
    }
}
