using System;
using System.Collections.Generic;
using System.Threading;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Activity;
using TrustSP.Models.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 服务员区「认账」（右列）——选中图标模板匹配（替代旧亮度判据）：
    /// 状态机知道点哪 → 点击 → 等动画 → 取最新帧 → 在格子内匹配「已选中」图标：
    ///   · 豆/杯/糖浆/雪顶 = 1yixuanzhong.bmp（橙色圆圈◎）；
    ///   · 基础配料（奶/冰/热水） = yes.bmp（对勾✔）。
    /// 匹配得分 ≥ selectedThreshold(0.7) = 已选；否则重试 ≤3 次 → 仍败返回 false 重置本单。
    /// 实测选中得分 0.89~0.91、未选 &lt;0.4，区分度远大于旧亮度(55~118 挤在阈值90附近)。
    /// 打发钮另用白圈占比校验（灰度&gt;200 像素占比 &gt;0.15）；dry-run 下跳过验证。
    /// </summary>
    public class PanelVerificationService
    {
        private readonly AutomationService _automation;
        private readonly WorkshopInputService _input;
        private readonly ILogService _log;
        private readonly TemplateLoader _templates;
        private const string DefaultSelectedKey = "1yixuanzhong"; // 豆/杯/糖浆/雪顶 的橙色圆圈◎
        private const string BaseSelectedKey = "yes";            // 基础配料(奶/冰/热水) 的对勾✔
        private const double DefaultSelectedThreshold = 0.70;
        /// <summary>已警告过的兜底键，避免每单刷同一条警告。</summary>
        private readonly HashSet<string> _warnedFallbackKeys = new(StringComparer.OrdinalIgnoreCase);

        public PanelVerificationService(AutomationService automation, WorkshopInputService input, ILogService log, TemplateLoader templates)
        {
            _automation = automation;
            _input = input;
            _log = log;
            _templates = templates;
        }

        private void Info(string m) => _log.LogInfo("[服务员区] " + m);
        private void Debug(string m) => _log.LogDebug("[服务员区] " + m);

        /// <summary>
        /// 点击选项格中心并校验「已选中」图标回执。成功 true；重试 maxRetries 次仍无选中图标 false（主循环 reset 本单）。
        /// tileRect=[x1,y1,x2,y2]（1080P 逻辑坐标），与截图引擎客户区帧坐标同源。
        /// selectedKey：选中图标模板键——默认 1yixuanzhong(圆圈◎)；基础配料传 yes(对勾✔)。
        /// </summary>
        public bool ClickAndVerify(int[] tileRect, string action, Action<(int Px, int Py)>? onClicked = null,
                                   string? selectedKey = null, (int X, int Y)? clickPoint = null)
        {
            var cfg = RoiCatalog.Roi.PanelA.SelectedDot;
            if (tileRect == null || tileRect.Length < 4) return false;
            int cx = clickPoint?.X ?? (tileRect[0] + tileRect[2]) / 2;
            int cy = clickPoint?.Y ?? (tileRect[1] + tileRect[3]) / 2;
            string key = string.IsNullOrWhiteSpace(selectedKey) ? DefaultSelectedKey : selectedKey;

            if (_input.DryRun)
            {
                Info($"[dry-run] 识别到 {action} → 将点击 逻辑({cx},{cy}) 并校验选中图标 {key}（空跑跳过验证）");
                return true;
            }

            var tpls = _templates?.Get(key) ?? Array.Empty<Mat>();
            if (tpls.Count == 0)
            {
                Debug($"[认账] 选中图标模板 {key} 未加载 → 无法校验 {action}，判失败（请检查 go/ 目录）");
                return false;
            }

            int max = cfg.MaxRetries > 0 ? cfg.MaxRetries : 3;
            double thr = cfg.SelectedThreshold > 0 ? cfg.SelectedThreshold : DefaultSelectedThreshold;

            // 点之前先看当前画面：如果这个格子已经是选中状态，直接认账通过、不再点（避免点一下把已选的反而点掉）。
            using (var cur = _automation.GetLatestFrame())
            {
                if (cur != null && !cur.Empty())
                {
                    double curScore = SelectedIconScore(cur, tileRect, tpls, out double qx, out double qy);
                    if (curScore >= thr)
                    {
                        Info($"[认账] 识别到 {action} 已处于选中状态（{key} {curScore:F3} ≥ {thr:F2} @({qx:F0},{qy:F0})）→ 不再点击");
                        return true;
                    }
                    Debug($"[认账] 点击前检查：{action} 当前未选中（{key} {curScore:F3} < {thr:F2}）→ 点击");
                }
            }

            for (int attempt = 1; attempt <= max; attempt++)
            {
                // 先验后点：上一轮的选中可能只是渲染慢了一帧没读到，此时再点一次会把已选的格子「反选」掉，
                // 于是越重试越选不上（16:06 那局的杯 medium 就是这个形态）。补点前先复查一次。
                if (attempt > 1)
                {
                    // 上一轮点击可能只是选中圈动画还没画出来：多等几帧复查，确认确实没选中才允许补点。
                    if (PollSelected(tileRect, tpls, thr, 700, out double preScore, out double px, out double py))
                    {
                        Info($"[认账] 补点前复查：{action} 上一轮点击其实已生效（{key} {preScore:F3} ≥ {thr:F2} @({px:F0},{py:F0})）→ 不再补点，避免反选");
                        return true;
                    }
                    Debug($"[认账] 补点前复查：{action} 仍未识别到 {key}（最高 {preScore:F3}）→ 才补点");
                }

                _input.ClickLogical(cx, cy, phys =>
                {
                    Info($"识别到 {action} → 点击 逻辑({cx},{cy}) 实际({phys.Px},{phys.Py})（第 {attempt}/{max} 次）");
                    onClicked?.Invoke(phys);
                });

                // 等 UI 动画，再轮询截图引擎最新帧：实测选中圈出现可能延迟到 ~1.2s（17:31 日志：点后 1.27s 才见到 1.000），
                // 之前只等 600ms 就补点，会把刚选中的格子反选掉。这里持续看新帧最长 1800ms，看到就停。
                double score = 0, sx = -1, sy = -1;
                if (PollSelected(tileRect, tpls, thr, 1800, out score, out sx, out sy))
                {
                    Info($"[认账] 识别到 {action} 选中图标 {key}：得分 {score:F3} ≥ {thr:F2} @({sx:F0},{sy:F0}) → 已选");
                    return true;
                }
                Debug($"[认账] 没识别到 {action} 选中图标 {key}：最高得分 {score:F3} < {thr:F2}（第 {attempt}/{max} 次，已轮询 1800ms）");
            }

            Debug($"[认账] 没识别到 {action} 选中图标 {key}（重试 {max} 次仍败）→ 返回失败，主循环重置本单重做");
            return false;
        }

        /// <summary>用最新一帧判断某个格子当前是否已显示选中图标（默认 Circle=1yixuanzhong，阈值 0.70）。</summary>
        public bool IsSelectedNow(int[] tileRect, string? selectedKey = null)
        {
            string key = string.IsNullOrWhiteSpace(selectedKey) ? DefaultSelectedKey : selectedKey;
            var tpls = _templates?.Get(key) ?? Array.Empty<Mat>();
            if (tileRect == null || tpls.Count == 0) return false;
            using var f = _automation.GetLatestFrame();
            if (f == null || f.Empty()) return false;
            double thr = RoiCatalog.Roi.PanelA.SelectedDot.SelectedThreshold > 0
                ? RoiCatalog.Roi.PanelA.SelectedDot.SelectedThreshold : DefaultSelectedThreshold;
            return SelectedIconScore(f, tileRect, tpls, out _, out _) >= thr;
        }

        /// <summary>在 timeoutMs 内反复取最新帧测选中图标得分，命中阈值立即返回 true；超时返回期间最高分。</summary>
        private bool PollSelected(int[] tileRect, IReadOnlyList<Mat> tpls, double thr, int timeoutMs,
                                  out double bestScore, out double hitX, out double hitY)
        {
            bestScore = 0; hitX = hitY = -1;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Thread.Sleep(80);
            while (true)
            {
                using (var frame = _automation.GetLatestFrame())
                {
                    if (frame != null && !frame.Empty())
                    {
                        double s = SelectedIconScore(frame, tileRect, tpls, out double x, out double y);
                        if (s > bestScore) { bestScore = s; hitX = x; hitY = y; }
                        if (s >= thr) return true;
                    }
                }
                if (sw.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(60);
            }
        }

        /// <summary>
        /// 在选项格内匹配「已选中」图标模板，返回最大归一化得分与命中位置（绝对帧坐标）。
        /// 搜索窗 = 格子矩形（实测选中圈固定在格右上角，落在框内），模板大于格子时以格中心扩展。
        /// </summary>
        private static double SelectedIconScore(Mat frame, int[] tileRect, IReadOnlyList<Mat> tpls, out double hitX, out double hitY)
        {
            hitX = hitY = -1;
            int x1 = Math.Max(0, Math.Min(tileRect[0], frame.Width));
            int y1 = Math.Max(0, Math.Min(tileRect[1], frame.Height));
            int x2 = Math.Max(0, Math.Min(tileRect[2], frame.Width));
            int y2 = Math.Max(0, Math.Min(tileRect[3], frame.Height));
            int w = x2 - x1, h = y2 - y1;
            if (w <= 4 || h <= 4) return 0;

            using var gray = new Mat();
            if (frame.Channels() > 1) Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            else frame.CopyTo(gray);

            double best = 0;
            foreach (var tpl in tpls)
            {
                // 选中徽标（圆圈◎）画在格子右上角，实测会超出格子标定框上沿/右沿（例：中杯格子 y 从 439 起，
                // 圆圈 ROI 从 y=427 起），只按格子大小扩 8px 的搜索窗会把圆圈裁掉一半 → 0.32~0.35 误判"没选中"。
                // 所以搜索窗在格子基础上四边各再外扩 36px，把右上角徽标完整包进来（邻格间距 150px，不会串格）。
                const int BadgePad = 36;
                int sw = Math.Max(w, tpl.Width) + 8 + BadgePad, sh = Math.Max(h, tpl.Height) + 8 + BadgePad;
                int cx = x1 + w / 2, cy = y1 + h / 2;
                int sx = Math.Max(0, Math.Min(cx - sw / 2, gray.Width - sw));
                int sy = Math.Max(0, Math.Min(cy - sh / 2, gray.Height - sh));
                if (sx + sw > gray.Width || sy + sh > gray.Height) continue;
                using var search = new Mat(gray, new Rect(sx, sy, sw, sh));
                if (tpl.Width > search.Width || tpl.Height > search.Height) continue;
                using var res = new Mat();
                Cv2.MatchTemplate(search, tpl, res, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(res, out _, out double maxVal, out Point loc, out _);
                if (maxVal > best) { best = maxVal; hitX = sx + loc.X + tpl.Width / 2.0; hitY = sy + loc.Y + tpl.Height / 2.0; }
            }
            return best;
        }

        /// <summary>找图定位的最低可接受分：低于此分视为「画面里没有这个东西」，宁可不点也不乱点。
        /// 依据 2026-12-15 实拍标定：真命中（多尺度后）0.82~0.98，翻错页时的假命中最高 0.77。</summary>
        public const double LocateMinScore = 0.78;

        /// <summary>面板「点之前」的硬门槛（用户口径 0.85）。图集里每个物件都有订单栏 1:1 与面板 1:1 两套裁切
        /// （xxx 与 xxx_btu），面板命中实测 0.90~1.00，所以 0.85 既拦假命中又不误杀真命中。</summary>
        public const double PanelClickThreshold = 0.85;

        /// <summary>
        /// 找图定位：在制作面板区域里模板匹配目标图标，返回命中框（1080P 逻辑坐标，即模板外接框）。
        /// 用于替代「按 roi.json 标定坐标硬点格子中心」——面板一旦位移/换分辨率，固定坐标会点空甚至点到别的东西上。
        /// 豆类走彩色模板（三种豆袋形状相同靠颜色区分），其余走灰度。
        /// 返回 false = 没找到（或分数过低），调用方应当「不点」而不是退回固定坐标。
        /// </summary>
        /// <summary>最近一次成功的找图尺度（灰度/彩色各一份）。命中过就记住，下次先试它，
        /// 命中即 1 次 MatchTemplate 收工，不再 15 档全扫 —— 这是"识别很慢"的主要来源。</summary>
        private static double _memScaleGray = 1.00;
        private static double _memScaleColor = 1.30;

        public enum LocateOutcome
        {
            /// <summary>定位成功（score 可能低于点击阈值，由调用方判断）。</summary>
            Found,
            /// <summary>模板存在、画面正常，但所有尺度都没匹配上。</summary>
            NotMatched,
            /// <summary>图集缺少该键的模板。</summary>
            TemplateMissing,
            /// <summary>截图引擎暂无新帧（空帧）。</summary>
            EmptyFrame,
        }

        public bool TryLocateItem(string templateKey, out int[] rect, out double score)
            => TryLocateItem(templateKey, out rect, out score, out _);

        public bool TryLocateItem(string templateKey, out int[] rect, out double score, out double scale)
            => TryLocateItem(templateKey, out rect, out score, out scale, out _);

        public bool TryLocateItem(string templateKey, out int[] rect, out double score, out double scale, out LocateOutcome outcome)
        {
            rect = Array.Empty<int>();
            score = 0;
            scale = 0;
            outcome = LocateOutcome.NotMatched;
            if (string.IsNullOrWhiteSpace(templateKey)) return false;

            bool color = IsColorKey(templateKey) || IsSyrupKey(templateKey);
            var tpls = (color ? _templates?.GetPanelColor(templateKey) : _templates?.GetPanel(templateKey)) ?? Array.Empty<Mat>();
            if (tpls.Count == 0)
            {
                // 图集里没有该键 → 只喊一声，不点。
                _log.LogWarning($"[服务员区] [找图] 图集缺少模板 {templateKey}（键名是否与图集图层名一致？）");
                outcome = LocateOutcome.TemplateMissing;
                return false;
            }

            using var frame = _automation.GetLatestFrame();
            if (frame == null || frame.Empty())
            {
                outcome = LocateOutcome.EmptyFrame;
                return false;
            }

            bool located = LocateInFrame(frame, tpls, color, LocateRoi(frame.Width, frame.Height), out rect, out score, out scale);
            outcome = located ? LocateOutcome.Found : LocateOutcome.NotMatched;
            return located;
        }

        /// <summary>必须走彩色模板的键：三种豆（同形异色）+ 三种糖浆（瓶形相同、只差颜色）。
        /// 牛奶/冰块/热水/雪顶外形各异，灰度就够，也更快。</summary>
        private static readonly HashSet<string> ColorKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "bean_fruit", "bean_wine", "bean_wood",
            "addins_vanilla", "addins_hazelnut", "addins_caramel",
        };

        public static bool IsColorKey(string key) => ColorKeys.Contains(key);

        /// <summary>[兼容旧名] 只认豆袋的旧判据，保留给外部调用。</summary>
        public static bool IsBeanColorKey(string key) => key.StartsWith("bean_", StringComparison.OrdinalIgnoreCase);

        private static bool IsSyrupKey(string key) => ColorKeys.Contains(key);

        /// <summary>在给定帧的 roi 里做模板匹配，返回命中框（帧绝对坐标）与最高分。</summary>
        public static bool LocateInFrame(Mat frame, IReadOnlyList<Mat> tpls, bool color, Rect roi,
                                         out int[] rect, out double score)
            => LocateInFrame(frame, tpls, color, roi, out rect, out score, out _);

        public static bool LocateInFrame(Mat frame, IReadOnlyList<Mat> tpls, bool color, Rect roi,
                                         out int[] rect, out double score, out double bestScale)
        {
            rect = Array.Empty<int>();
            score = 0;
            bestScale = 0;
            if (frame == null || frame.Empty() || tpls == null || tpls.Count == 0) return false;

            // 多尺度：图集图块是订单栏 1:1，面板把同一张图放大约 1.3 倍渲染（实拍拟合 0.85@1.30），
            // 所以跨度 0.60~1.40、步长 0.05；上一轮命中的尺度排第一个，命中就直接停。
            const double MinScale = 0.60, MaxScale = 1.40, Step = 0.05;

            double mem = color ? _memScaleColor : _memScaleGray;
            var scales = new List<double>(20) { Math.Round(mem, 2) };
            for (double s = MinScale; s <= MaxScale + 1e-9; s += Step)
            {
                double r = Math.Round(s, 2);
                if (Math.Abs(r - mem) < 0.005) continue;
                scales.Add(r);
            }

            if (color)
            {
                using var bgr = new Mat();
                if (frame.Channels() == 4) Cv2.CvtColor(frame, bgr, ColorConversionCodes.BGRA2BGR);
                else if (frame.Channels() == 1) Cv2.CvtColor(frame, bgr, ColorConversionCodes.GRAY2BGR);
                else frame.CopyTo(bgr);
                using var area = new Mat(bgr, roi);

                for (int i = 0; i < scales.Count; i++)
                {
                    double s = scales[i];
                    Point bestLoc = default; OpenCvSharp.Size bestSize = default;
                    double roundBest = 0;
                    foreach (var tpl in tpls)
                    {
                        if (tpl.Channels() != area.Channels()) continue;
                        int tw = (int)Math.Round(tpl.Width * s), th = (int)Math.Round(tpl.Height * s);
                        if (tw < 12 || th < 12 || tw > area.Width || th > area.Height) continue;
                        using var scaled = new Mat();
                        Cv2.Resize(tpl, scaled, new OpenCvSharp.Size(tw, th), 0, 0, InterpolationFlags.Area);
                        using var res = new Mat();
                        Cv2.MatchTemplate(area, scaled, res, TemplateMatchModes.CCoeffNormed);
                        Cv2.MinMaxLoc(res, out _, out double maxVal, out _, out Point loc);
                        if (maxVal > roundBest) { roundBest = maxVal; bestLoc = loc; bestSize = new OpenCvSharp.Size(tw, th); }
                    }
                    if (roundBest > score && bestSize.Width > 0)
                    {
                        score = roundBest;
                        bestScale = s;
                        int bx = roi.X + bestLoc.X, by = roi.Y + bestLoc.Y;
                        rect = new[] { bx, by, bx + bestSize.Width, by + bestSize.Height };
                    }
                    if (score >= PanelClickThreshold) break; // 够 0.85 就收工，不再扫其它档
                }
                if (score > 0 && bestScale > 0) _memScaleColor = bestScale;
                return score > 0;
            }

            var list = new List<Mat>(tpls);
            for (int i = 0; i < scales.Count; i++)
            {
                double s = scales[i];
                if (!ImageMatcher.MatchMulti(frame, list, roi, s, double.NegativeInfinity, out var r, out double sc)) continue;
                if (sc > score)
                {
                    score = sc;
                    bestScale = s;
                    rect = new[] { r.X, r.Y, r.X + r.Width, r.Y + r.Height };
                }
                if (score >= PanelClickThreshold) break;
            }
            if (score > 0 && bestScale > 0) _memScaleGray = bestScale;
            return score > 0;
        }

        /// <summary>制作面板找图区：panelA/panelB 全部标定框的并集外扩 80px（面板位移 80px 内仍能搜到）。</summary>
        public static Rect LocateRoi(int frameW, int frameH)
        {
            int x1 = int.MaxValue, y1 = int.MaxValue, x2 = 0, y2 = 0;
            void Add(int[]? r)
            {
                if (r == null || r.Length < 4) return;
                x1 = Math.Min(x1, r[0]); y1 = Math.Min(y1, r[1]);
                x2 = Math.Max(x2, r[2]); y2 = Math.Max(y2, r[3]);
            }

            var a = RoiCatalog.Roi.PanelA;
            if (a != null)
            {
                foreach (var kv in a.Beans) Add(kv.Value);
                foreach (var kv in a.Cups) Add(kv.Value);
            }
            var b = RoiCatalog.Roi.PanelB;
            if (b != null)
            {
                foreach (var kv in b.Base) Add(kv.Value);
                foreach (var kv in b.Syrup) Add(kv.Value);
                Add(b.Snowcap);
            }

            if (x2 <= x1 || y2 <= y1) return new Rect(0, 0, frameW, frameH);

            const int pad = 80;
            int rx = Math.Max(0, x1 - pad), ry = Math.Max(0, y1 - pad);
            int rw = Math.Min(frameW - rx, (x2 - x1) + pad * 2);
            int rh = Math.Min(frameH - ry, (y2 - y1) + pad * 2);
            return new Rect(rx, ry, Math.Max(8, rw), Math.Max(8, rh));
        }

        /// <summary>点打发钮 → 等亮灯动画 → 取截图引擎最新帧读白圈占比校验（不复用选项格亮灯机制）。</summary>
        public bool ClickFrothAndVerifyWhite(int[] rect, string action)
        {
            if (rect == null || rect.Length < 4) return false;
            int cx = (rect[0] + rect[2]) / 2, cy = (rect[1] + rect[3]) / 2;
            var cfg = RoiCatalog.Roi.PanelA.SelectedDot;
            if (_input.DryRun)
            {
                Info($"[dry-run] 识别到 {action} → 将点击 逻辑({cx},{cy}) 并读白圈占比（空跑跳过验证）");
                return true;
            }
            int max = cfg.MaxRetries > 0 ? cfg.MaxRetries : 3;
            for (int attempt = 1; attempt <= max; attempt++)
            {
                _input.ClickLogical(cx, cy, phys =>
                    Info($"识别到 {action} → 点击 逻辑({cx},{cy}) 实际({phys.Px},{phys.Py})（第 {attempt}/{max} 次）"));
                Thread.Sleep(cfg.WaitMsAfterClick > 0 ? cfg.WaitMsAfterClick : 150);
                using var frame = _automation.GetLatestFrame();
                if (frame == null || frame.Empty())
                {
                    Debug($"[认账] 没识别到：{action} 后截图引擎暂无最新帧（第 {attempt}/{max} 次）");
                    continue;
                }
                if (IsFrothActivated(frame)) return true;
                Debug($"[认账] 没识别到 {action} 白圈激活（第 {attempt}/{max} 次）");
            }
            Debug($"[认账] 没识别到 {action} 白圈（重试 {max} 次仍败）→ 返回失败");
            return false;
        }

        /// <summary>打发钮白圈占比校验：灰度 &gt;200 像素占比 &gt;activeWhiteRatio = 已激活。亮度统计走 ColorMatcher。</summary>
        public bool IsFrothActivated(Mat frame)
        {
            var fb = RoiCatalog.Roi.FrothButton;
            var rect = fb.Rect;
            if (rect == null || rect.Length < 4 || frame == null || frame.Empty()) return false;
            if (rect[2] - rect[0] <= 4 || rect[3] - rect[1] <= 4) return false;

            int whiteTh = fb.WhitePixelThreshold > 0 ? fb.WhitePixelThreshold : 200;
            var roi = new Rect(rect[0], rect[1], rect[2] - rect[0], rect[3] - rect[1]);
            double ratio = ColorMatcher.BrightRatio(frame, roi, whiteTh);
            bool active = ratio > fb.ActiveWhiteRatio;
            if (active) Info($"[认账] 识别到打发钮白圈：占比 {ratio:F3} > {fb.ActiveWhiteRatio:F2} → 激活");
            else Debug($"[认账] 没识别到打发钮白圈：占比 {ratio:F3} ≤ {fb.ActiveWhiteRatio:F2} → 未激活");
            return active;
        }
    }
}
