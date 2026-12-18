using System;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Activity;
using TrustSP.Models.Activities.CoffeeWorkshop;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 控火/牛奶打发 QTE（用户实测机制，非摇杆）：
    ///   0) 阶段锚点：labelRect[1319,428,1455,473] 内用 huohou.bmp（"精确火候"文字）模板匹配，
    ///      识别到（≥0.7）才确认进入控火画面、才开始长按空格；未识别到不按空格。
    ///   1) 进入 QTE → 长按空格不松手，槽内游标（米黄色块）持续上升；
    ///   2) 判停带 perfectZone[1259,440,1296,456] 内出现 stopColor=f6ecc3(RGB米黄) 且占比≥hitRatio → 松开空格；
    ///   3) 松手即完成：判停带内见米黄→松手（完美）；判停带下方见米黄→松手（时机决定评分，游戏照样接受）；
    ///      判定条消失（huohou 锚点掉下阈值）→ 也松手结束。火候不超槽 rect[1258,284,1299,800]。
    ///   4) 硬上限 maxDurationMs 到点必松手（防卡键/卡死），IsFinished=true 让状态机离开 QTE 态。
    /// 只决策"该按下还是该松开"，真正的键盘走 WorkshopInputService（统一输入路由、dry-run 拦截）。
    /// 日志：进入QTE/命中/松手/兜底 → info；每帧颜色占比/状态 → debug。
    /// </summary>
    public class HeatControlService
    {
        private readonly WorkshopInputService _input;
        private readonly TemplateLoader _templates;
        private readonly GaugeControlRoi _cfg;
        private const string AnchorTemplateKey = "huohou"; // go/huohou.bmp "精确火候"文字锚点
        private const double AnchorThreshold = 0.70;

        // 会话状态（每次进入 Brewing/Frothing 由 BeginSession 重置）
        private DateTime? _sessionStart;   // 首次按下空格时刻 = 硬上限起点
        private bool _settled;             // 是否已命中判停带
        private bool _finished;            // 本轮 QTE 是否已结束

        // 判停颜色 BGR 三元组（由 stopColor RGB 十六进制转换），缓存避免每帧解析
        private readonly (int B, int G, int R) _stopColor;
        private readonly int _tol;

        public bool IsFinished => _finished;
        public bool IsSettled => _settled;

        public HeatControlService(WorkshopInputService input, TemplateLoader templates)
        {
            _input = input;
            _templates = templates;
            var gauge = RoiCatalog.IsLoaded ? RoiCatalog.Roi.Gauge : new GaugeRoi();
            _cfg = gauge.Control ?? new GaugeControlRoi();
            _stopColor = ColorMatcher.TryParseBgr(gauge.StopColor) ?? (195, 236, 246); // 默认 f6ecc3
            _tol = gauge.ColorTolerance > 0 ? gauge.ColorTolerance : 28;
        }

        /// <summary>开始新一轮：重置计时/命中状态；不在这里按空格，等首帧画面确认后再按。</summary>
        public void BeginSession(Action<string>? info = null)
        {
            // 防御：若上次异常导致 _spaceHeld 残留为 true，不强制松开的话
            // Apply 里 !_input.IsSpaceHeld 永远不成立 → _sessionStart 恒 null → elapsedMs 恒 0 → 硬上限/过冲/锚点消失全部失效
            _input.ForceSpaceUp();
            _sessionStart = null;
            _settled = false;
            _finished = false;
            info?.Invoke("[火候] 会话开始：等待画面 → 长按空格升火，判停带出现米黄即松手");
        }

        /// <summary>强制结束本轮，务必松开空格（步骤名跳变/重置/兜底）。</summary>
        public void EndSession(string reason, Action<string>? info = null)
        {
            if (_finished && !_input.IsSpaceHeld) return;
            _finished = true;
            if (_input.IsSpaceHeld)
            {
                _input.SpaceUp(() => info?.Invoke($"[火候] 结束（{reason}）→ 松开空格"));
            }
            else
            {
                info?.Invoke($"[火候] 结束（{reason}）");
            }
        }

        /// <summary>
        /// 每帧调用：驱动长按空格闭环。返回本轮等待毫秒（给状态机累加计时）。
        /// </summary>
        public int Apply(Mat frame, Action<string>? info = null, Action<string>? debug = null)
        {
            int period = _cfg.PeriodMs > 0 ? _cfg.PeriodMs : 50;
            if (_finished)
            {
                _input.ForceSpaceUp(); // 结束态绝不残留按键
                return 0;
            }
            if (frame == null || frame.Empty())
            {
                debug?.Invoke("[火候] 空帧 → 保持现状，不松手");
                return period;
            }

            var gauge = RoiCatalog.Roi.Gauge;
            var slot = RectFrom(gauge.Rect, 0, 0, frame.Width, frame.Height);
            var band = RectFrom(gauge.PerfectZone, 0, 0, frame.Width, frame.Height);
            if (slot.Width <= 4 || slot.Height <= 4 || band.Width <= 2 || band.Height <= 2)
            {
                debug?.Invoke($"[火候] 槽/判停带 ROI 无效 slot={slot} band={band} → 保持现状");
                return period;
            }

            // ── 阶段锚点：labelRect 内 huohou.bmp("精确火候")模板匹配 ──
            var labelRect = RectFrom(gauge.LabelRect, 0, 0, frame.Width, frame.Height);
            double anchorScore = LabelAnchorScore(frame, labelRect, debug);
            bool anchorHit = anchorScore >= AnchorThreshold;

            // ── 判停带颜色命中占比（找色走 ColorMatcher）──
            double hitRatio = ColorMatcher.Ratio(frame, band, _stopColor, _tol);
            double threshold = gauge.HitRatio > 0 ? gauge.HitRatio : 0.25;

            debug?.Invoke($"[火候] 锚点={anchorScore:F3}(≥{AnchorThreshold:F2}?{(anchorHit ? "命中" : "未中")}) " +
                          $"判停带 {band.Width}x{band.Height}@({band.X},{band.Y}) " +
                          $"米黄占比={hitRatio:F3} 阈值={threshold:F2} " +
                          $"槽={slot.Width}x{slot.Height}@({slot.X},{slot.Y}) 空格={(_input.IsSpaceHeld ? "按住" : "松开")}");

            // ── 首次进入：必须识别到 huohou 阶段锚点才长按空格，避免空帧/非控火画面按空火 ──
            if (!_input.IsSpaceHeld && !_settled)
            {
                if (!anchorHit)
                {
                    debug?.Invoke($"[火候] 未识别到 huohou 锚点（得分 {anchorScore:F3} < {AnchorThreshold:F2}）→ 非控火画面，暂不按空格");
                    return period;
                }
                _sessionStart = DateTime.Now;
                // 醒目 info：一眼确认控火是否真正触发（方便日志 grep「精准控火」「按住空格不松手」）
                _input.SpaceDown(() => info?.Invoke(
                    $"[控火] ★★★ 识别到精准控火（huohou 锚点 {anchorScore:F3}）→ 按住空格不松手！" +
                    $"游标持续上涨中，等判停带 y={band.Y}~{band.Y + band.Height} 出现米黄 RGB={gauge.StopColor} 才松手 ★★★"));
            }

            double elapsedMs = _sessionStart.HasValue
                ? (DateTime.Now - _sessionStart.Value).TotalMilliseconds : 0;
            int maxMs = _cfg.MaxDurationMs > 0 ? _cfg.MaxDurationMs : 8000;

            // ── 命中判停带 → 松手结束 ──
            if (hitRatio >= threshold)
            {
                _settled = true;
                debug?.Invoke($"[火候] 米黄占比 {hitRatio:F3} ≥ {threshold:F2} → 命中判停带");
                EndSession($"命中精确火候（占比{hitRatio:F3}，{elapsedMs:F0}ms）", info);
                return 0;
            }

            // ── 进度涨过判停带：带【下方】槽区出现米黄 → 松手完成 ──
            // 用户实测：松手即完成，米黄顶端越过判停带只影响评分、游戏照样接受，不存在"过头失败"。
            // 加 250ms 门槛：避开刚按下空格时上一轮残留米黄导致的 0ms 误松，给进度条留出上涨时间。
            if (elapsedMs >= 250 && IsOvershot(frame, slot, band, _stopColor, _tol))
            {
                info?.Invoke($"[火候] 进度已涨过判停带（下方槽区见米黄，{elapsedMs:F0}ms）→ 松手完成");
                EndSession("松手完成（涨过判停带）", info);
                return 0;
            }

            // ── 精准控火条消失 → 本段结束（用户实测：条消失即结束，松手即完成，完美度只影响评分）──
            // 按住期间"精确火候"锚点掉下阈值，说明游戏已把判定条收起（这一段/本单已结束）。
            // 加 300ms 门槛：避开刚按下时锚点瞬时抖动；此时务必松手，不能一直按到 8s 硬上限。
            if (elapsedMs >= 300 && !anchorHit)
            {
                info?.Invoke($"[火候] 精准控火条消失（锚点 {anchorScore:F3} < {AnchorThreshold:F2}，{elapsedMs:F0}ms）→ 松手，本段结束");
                EndSession("精准控火条消失", info);
                return 0;
            }

            // ── 硬上限兜底 ──
            if (elapsedMs >= maxMs)
            {
                info?.Invoke($"[火候] 硬上限到点（{elapsedMs:F0}ms≥{maxMs}）→ 强制松手退出，防卡键");
                EndSession("硬上限兜底", info);
                return 0;
            }

            debug?.Invoke($"[火候] 已按住 {elapsedMs:F0}ms，米黄占比 {hitRatio:F3} < {threshold:F2} → 继续升火");
            return period;
        }

        /// <summary>
        /// 阶段锚点得分：在 labelRect 内用 huohou.bmp("精确火候")做 TM_CCOEFF_NORMED 匹配，取最大得分。
        /// 模板缺失/未加载/ROI 无效返回 0，并 debug 说明原因，便于自查。
        /// </summary>
        /// <summary>
        /// 供状态机"看画面探测"用：当前帧是否出现"精确火候"判定条（huohou 锚点 ≥0.7）。
        /// 不按键、不改会话状态，纯检测。有→这一单要走控火/打发；没有→跳过。
        /// </summary>
        public bool HasQteGauge(Mat frame, Action<string>? debug = null)
        {
            if (frame == null || frame.Empty()) return false;
            var labelRect = RectFrom(RoiCatalog.Roi.Gauge.LabelRect, 0, 0, frame.Width, frame.Height);
            double score = LabelAnchorScore(frame, labelRect, debug);
            debug?.Invoke($"[火候] 画面探测 huohou 锚点={score:F3} → {(score >= AnchorThreshold ? "有条，需控火/打发" : "无条，跳过")}");
            return score >= AnchorThreshold;
        }

        private double LabelAnchorScore(Mat frame, Rect labelRect, Action<string>? debug)
        {
            if (labelRect.Width <= 4 || labelRect.Height <= 4)
            {
                debug?.Invoke($"[火候] huohou 锚点 ROI 无效 {labelRect}");
                return 0;
            }
            var tpls = _templates?.Get(AnchorTemplateKey) ?? Array.Empty<Mat>();
            if (tpls.Count == 0)
            {
                debug?.Invoke($"[火候] huohou 锚点模板未加载（key={AnchorTemplateKey}）→ 阶段识别不可用");
                return 0;
            }
            // 只把锚点 ROI 裁剪块转灰度（原实现每帧整张 1920x1080 转灰度，Step 里还重复多次）
            using var colorRoi = new Mat(frame, labelRect);
            using var grayRoi = new Mat();
            if (colorRoi.Channels() > 1) Cv2.CvtColor(colorRoi, grayRoi, ColorConversionCodes.BGR2GRAY);
            else colorRoi.CopyTo(grayRoi);
            double best = 0;
            foreach (var tpl in tpls)
            {
                if (tpl.Width > grayRoi.Width || tpl.Height > grayRoi.Height) continue;
                using var res = new Mat();
                Cv2.MatchTemplate(grayRoi, tpl, res, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(res, out _, out double maxVal, out _, out _);
                if (maxVal > best) best = maxVal;
            }
            return best;
        }

        /// <summary>
        /// 进度到位检测：进度条从槽底往上上涨，判停带【下方】槽区出现米黄，
        /// 说明顶端已涨过判停带 → 松手完成（评分由松手时机决定，游戏都接受）。
        /// 用户实测机制：松手即完成，不存在"过头失败"，故查下方即可，不查上方。
        /// </summary>
        private static bool IsOvershot(Mat frame, Rect slot, Rect band, (int B, int G, int R) stopBgr, int tol)
        {
            int belowTop = band.Y + band.Height + 6;
            int belowH = Math.Max(12, band.Height * 3);
            belowH = Math.Min(belowH, slot.Y + slot.Height - belowTop);
            if (belowH <= 4) return false;
            var below = new Rect(band.X, belowTop, band.Width, belowH);
            return ColorMatcher.Ratio(frame, below, stopBgr, tol) >= 0.20;
        }

        /// <summary>int[4]=[x1,y1,x2,y2] → 裁剪到画布内的 Rect。</summary>
        private static Rect RectFrom(int[] a, int cx, int cy, int w, int h)
        {
            if (a == null || a.Length < 4) return new Rect(cx, cy, 0, 0);
            int x1 = Math.Max(0, Math.Min(a[0], w));
            int y1 = Math.Max(0, Math.Min(a[1], h));
            int x2 = Math.Max(0, Math.Min(a[2], w));
            int y2 = Math.Max(0, Math.Min(a[3], h));
            return new Rect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
        }
    }
}
