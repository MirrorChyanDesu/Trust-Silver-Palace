using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Activity;
using TrustSP.Models.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 客户区「认图」（左列五步）——只认图、不碰输入、不认面板：
    ///   1 切格：订单栏 ROI (48,215,560,345) → 槽中心 x=201/303/405/507 y=280 → 110x130 格
    ///   2 判空：Canny(80,200) 边缘密度；&lt;0.05 绝对空跳过，0.05~0.065 复核，&gt;=0.065 有货；槽4 避最右20px
    ///   3 匹配：非空格对 13 模板 TM_CCOEFF_NORMED 取最大分；&gt;=0.55 接受，0.45~0.55 复核日志
    ///   4 稳定帧：连续 3 帧一致（跨帧状态在主循环读订单阶段做，此处只出单帧结果）
    ///   5 真值表：图标名→ID→组合→头像，查 101 合法组合，过了才输出需求向量
    /// 头像槽单独处理：只测金色环 HSV(H20-40,S&gt;100,V&gt;120) 占比 &gt;10% = 当前客户（不认是谁）。
    /// 日志：info=识别到了什么；debug=没识别到 / 取到哪些图比对。
    /// </summary>
    public class OrderRecognitionService
    {
        private readonly TemplateLoader _templates;
        private readonly ILogService _log;

        // 13 个物品模板键（与 manifest.orderBarTemplates 一致）
        private static readonly string[] ItemKeys =
        {
            "bean_fruit", "bean_wine", "bean_wood",
            "cup_small", "cup_medium", "cup_large",
            "addins_milk", "addins_ice", "addins_vanilla", "addins_hazelnut",
            "addins_caramel", "addins_hotwater", "addins_snowcap"
        };

        // ── 按槽位类别约束候选模板（用户确认规则）──
        // 槽1=必定咖啡豆；槽4 雪顶几率约70%，也可能是基础配料/糖浆（但绝不是豆/杯）；
        // 槽2/3 不固定：都可能出现 基础配料(奶/冰/热水)/糖浆(香草/榛果/焦糖)/雪顶；
        // 区别是槽2还可能是杯子，槽3不可能是杯子；豆绝不出现在 2/3/4 位。
        private static readonly string[] Slot1Keys = { "bean_fruit", "bean_wine", "bean_wood" };
        private static readonly string[] Slot2Keys =
        {
            "cup_small", "cup_medium", "cup_large",
            "addins_milk", "addins_ice", "addins_hotwater",
            "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_snowcap"
        };
        private static readonly string[] Slot3Keys =
        {
            "addins_milk", "addins_ice", "addins_hotwater",
            "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_snowcap"
        };
        private static readonly string[] Slot4Keys = { "addins_milk", "addins_ice", "addins_hotwater", "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_snowcap" };

        // 糖浆三瓶同形（香草/榛果/焦糖），只靠颜色区分。
        private static readonly HashSet<string> SyrupKeys = new(StringComparer.OrdinalIgnoreCase)
        { "addins_vanilla", "addins_hazelnut", "addins_caramel" };

        // 色相占比低于此值视为“没有该颜色”（滤掉 S/V 下限没滤干净的零星噪点）。
        private const double MinHueRatio = 0.01;

        // HSV 色相带（OpenCV 口径：H 0~180 = 角度/2，S/V 0~255）。
        // 参考色与色相：香果橙 26°、木香黄绿 72°、酒香蓝 218°、焦糖红 12°、榛果黄 42°、香草蓝 208°。
        // 实机渲染比参考色更暗更灰，所以按“色相带”判、不按 RGB 精确容差；S/V 下限滤掉暗底与白描边。
        private static readonly (string Key, (int H, int S, int V) Low, (int H, int S, int V) High)[] BeanColorBands =
        {
            ("bean_fruit", (9, 40, 60), (17, 255, 255)),    // 橙 18~35°
            ("bean_wood",  (30, 40, 60), (45, 255, 255)),   // 黄绿 60~90°
            ("bean_wine",  (105, 40, 60), (120, 255, 255)), // 蓝 210~240°
        };

        private static readonly (string Key, (int H, int S, int V) Low, (int H, int S, int V) High)[] SyrupColorBands =
        {
            ("addins_caramel",  (0, 40, 60), (9, 255, 255)),    // 红 0~18°
            ("addins_hazelnut", (17, 40, 60), (30, 255, 255)),  // 黄 35~60°
            ("addins_vanilla",  (95, 40, 60), (110, 255, 255)), // 蓝 190~220°
        };

        private static string[] KeysForSlot(int slot) => slot switch
        {
            0 => Slot1Keys,
            1 => Slot2Keys,
            2 => Slot3Keys,
            3 => Slot4Keys,
            _ => ItemKeys
        };

        public OrderRecognitionService(TemplateLoader templates, ILogService log)
        {
            _templates = templates;
            _log = log;
        }

        private void Info(string m) => _log.LogInfo("[客户区] " + m);
        private void Debug(string m) => _log.LogDebug("[客户区] " + m);

        /// <summary>解析一帧订单栏（客户区认图五步）。frame 为 1920x1080 客户区帧。</summary>
        public RecognitionResult Parse(Mat frame) => Parse(frame, null);

        /// <summary>解析一帧订单栏；frameGray 为调用方已转好的整帧灰度（复用，避免本方法重复 CvtColor）。</summary>
        public RecognitionResult Parse(Mat frame, Mat? frameGray)
        {
            var result = new RecognitionResult();
            if (frame == null || frame.Empty())
            {
                result.Note = "空帧";
                Debug("[识别] 没识别到：空帧（截图引擎暂无画面）");
                return result;
            }

            var roi = RoiCatalog.Roi.OrderBar;
            var manifest = RoiCatalog.Manifest;
            Debug($"[识别] 取到截图引擎最新帧 {frame.Width}x{frame.Height}，开始解析订单栏");

            int cannyLow = roi.CannyLow > 0 ? roi.CannyLow : 80;
            int cannyHigh = roi.CannyHigh > 0 ? roi.CannyHigh : 200;
            double emptyTh = roi.EmptyEdgeDensityThreshold > 0 ? roi.EmptyEdgeDensityThreshold : 0.05;
            double occupiedTh = roi.OccupiedEdgeDensityThreshold > 0 ? roi.OccupiedEdgeDensityThreshold : 0.065;
            double accept = roi.TemplateScoreAccept > 0 ? roi.TemplateScoreAccept : 0.55;
            double review = roi.TemplateScoreReview > 0 ? roi.TemplateScoreReview : 0.45;

            using var tempGray = new Mat();
            Mat gray;
            if (frameGray != null && !frameGray.Empty() && frameGray.Channels() == 1 &&
                frameGray.Width == frame.Width && frameGray.Height == frame.Height)
            {
                gray = frameGray;
            }
            else
            {
                if (frame.Channels() > 1) Cv2.CvtColor(frame, tempGray, ColorConversionCodes.BGR2GRAY);
                else frame.CopyTo(tempGray);
                gray = tempGray;
            }

            // 豆袋专用：三种豆形状相同仅颜色不同（果香橙/清香蓝/木香绿），灰度匹配分不开。
            // 豆槽（i==0）改用彩色帧 + 彩色模板匹配，让颜色参与打分；无彩色模板时回退灰度。
            Mat colorFrame = frame.Channels() >= 3 ? frame : null!;
            bool hasColorBeans = colorFrame != null && _templates.GetColor("bean_fruit").Count > 0;

            var beanIds = new List<int>();
            var cupIds = new List<int>();
            var addinIds = new List<int>();
            var allScores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); // 模板键→全帧最高分

            // 目标行：交付后第二位升到第一位，当前该服务的客户在第一位行。
            // 两行都便宜判空（Canny 边缘密度），选有货的那行；都有货优先第一位（当前服务中）。
            // 这样第一位服务中读第一位、第一位走了第二位升上来仍读第一位，不再死读空掉的第二行。
            var slots = roi.CustomerSlots;
            int firstCount = CountOccupiedSlots(gray, slots.First, roi.SkipRightPxLastSlot, cannyLow, cannyHigh, emptyTh);
            int secondCount = CountOccupiedSlots(gray, slots.Second, roi.SkipRightPxLastSlot, cannyLow, cannyHigh, emptyTh);
            bool useFirst;
            if (firstCount > 0) useFirst = true;
            else if (secondCount > 0) useFirst = false;
            else useFirst = string.Equals(slots.TargetRow, "first", StringComparison.OrdinalIgnoreCase);
            var row = useFirst ? slots.First : slots.Second;
            string rowName = useFirst ? "第一位(服务中)" : "第二位(预判)";
            Debug($"[识别] 目标客户行={rowName}（两行判空 第一位={firstCount}槽/第二位={secondCount}槽，优先当前客户）");

            for (int i = 0; i < 4; i++)
            {
                int[]? slotRect = row.ByIndex(i);
                if (slotRect == null || slotRect.Length < 4)
                {
                    result.SlotEmpty[i] = true;
                    Debug($"[识别] 槽{i + 1} 没识别到：未配置实测框");
                    continue;
                }
                int x1 = Math.Max(0, slotRect[0]), y1 = Math.Max(0, slotRect[1]);
                int w = Math.Min(slotRect[2] - slotRect[0], gray.Width - x1);
                int h = Math.Min(slotRect[3] - slotRect[1], gray.Height - y1);
                var cropRect = new Rect(x1, y1, w, h);
                if (cropRect.Width <= 4 || cropRect.Height <= 4)
                {
                    result.SlotEmpty[i] = true;
                    Debug($"[识别] 槽{i + 1} 没识别到：裁剪区越界 rect=[{string.Join(",", slotRect)}]");
                    continue;
                }

                using var slot = new Mat(gray, cropRect);

                // 第2步 判空：Canny 边缘密度
                int skipRight = i == 3 ? roi.SkipRightPxLastSlot : 0;
                double edgeDensity = EdgeDensity(slot, skipRight, cannyLow, cannyHigh);
                if (edgeDensity < emptyTh)
                {
                    result.SlotEmpty[i] = true;
                    result.SlotIcons[i] = "";
                    result.SlotScores[i] = 0;
                    Debug($"[识别] {rowName} 槽{i + 1} 判空：边缘密度 {edgeDensity:F3} < {emptyTh:F3}");
                    continue;
                }
                if (edgeDensity < occupiedTh)
                    Debug($"[识别] {rowName} 槽{i + 1} 复核带：边缘密度 {edgeDensity:F3} 在 {emptyTh:F3}~{occupiedTh:F3} 之间");

                // 第3步 按类别约束匹配（关键：不再是全13模板盲匹配）
                // 同形异色（豆/糖浆）不再用 NCC 比色：CCoeffNormed 逐通道减均值、本质比“明暗纹理”不比色相，
                // 红焦糖(H≈19°)与黄榛果(H≈38°)只差约 19°，会被挤到同一瓶上互相顶掉。改为「形状定位 + HSV 色相三选一」。
                var keys = KeysForSlot(i);
                string bestKey = "";
                double bestScore = 0;
                int compared = 0;
                int cx = x1 + w / 2, cy = y1 + h / 2;
                var slotDetail = new List<string>();   // 每张模板/每种颜色的得分明细，供 info 汇总

                if (i == 0 && colorFrame != null)
                {
                    // 槽1 豆：位置固定，三种豆同形只靠颜色区分。直接在豆槽 ROI 内做 HSV 色相三选一，
                    // 比“目标色相带占比”，对实机渲染偏暗偏灰（参考色是纯色）不敏感。
                    var beanRoi = InsetRoi(cropRect);
                    var (beanKey, beanRatio, ratios) = ClassifyByHue(colorFrame, beanRoi, BeanColorBands);
                    if (beanKey != null && beanRatio >= MinHueRatio)
                    {
                        bestKey = beanKey;
                        bestScore = 1.0;   // 豆槽非空必是豆，色相命中即接受；占比仅作日志
                        compared = BeanColorBands.Length;
                        foreach (var r in ratios)
                        {
                            slotDetail.Add($"{r.Key}={r.Ratio:F3}");
                            allScores[r.Key] = r.Ratio;
                        }
                        Debug($"[识别][色相] {rowName} 槽1 豆色三选一 | {string.Join("  ", slotDetail)} | 判定={bestKey}");
                    }
                }
                else
                {
                    // 非豆槽：先按形状匹配定位；糖浆（同形异色）定位后再做色相三选一。
                    // 杯/奶/冰/热水/雪顶形状不同，沿用原模板匹配；糖浆三瓶形状相同，灰度 NCC 分不开红/黄，
                    // 所以糖浆只用一张灰度模板做「定位 + 形状分」，颜色交给 HSV 色相判定。
                    foreach (var key in keys)
                    {
                        if (SyrupKeys.Contains(key)) continue;   // 糖浆统一在下方处理，避免三张同形模板各打各分

                        bool wantColor = hasColorBeans &&
                                         (key.StartsWith("cup_", StringComparison.OrdinalIgnoreCase) ||
                                          key.StartsWith("addins_", StringComparison.OrdinalIgnoreCase));
                        var colorList = wantColor ? _templates.GetColor(key) : Array.Empty<Mat>();
                        bool colorTpl = colorList.Count > 0;      // 没有彩色版自动回落灰度
                        var tplList = colorTpl ? colorList : _templates.Get(key);
                        Mat srcMat = colorTpl ? colorFrame! : gray;
                        foreach (var tpl in tplList)
                        {
                            var (ok, maxVal, _) = MatchOne(srcMat, tpl, cx, cy, w, h);
                            if (!ok) continue;
                            compared++;
                            if (colorTpl) Debug($"[识别][彩色] 槽{i + 1} {key} 彩色匹配={maxVal:F3}");
                            string verdict = maxVal >= accept ? "接受" : maxVal >= review ? "复核" : "拒收";
                            slotDetail.Add($"{key}={maxVal:F3}[{verdict}]");
                            Debug($"[识别] {rowName} 槽{i + 1} {key} 得分={maxVal:F3} {verdict}（阈值 接受≥{accept:F2} 复核≥{review:F2}）");
                            if (maxVal > bestScore) { bestScore = maxVal; bestKey = key; }
                            // 每张模板在全帧的最大分（供真值表约束修正用：配料瓶型相近，不能只看槽内最佳）
                            if (!allScores.TryGetValue(key, out double prev) || maxVal > prev) allScores[key] = maxVal;
                        }
                    }

                    // 糖浆：位置不唯一（槽2/3/4 都可能出现），但同槽内居中；一张灰度模板即可定位。
                    if (keys.Any(SyrupKeys.Contains))
                    {
                        double syrupShape = 0;
                        Point syrupLoc = default;
                        int syrupW = 0, syrupH = 0;
                        var locTpls = _templates.Get("addins_vanilla");
                        foreach (var tpl in locTpls)
                        {
                            var (ok, v, loc) = MatchOne(gray, tpl, cx, cy, w, h);
                            if (ok && v > syrupShape) { syrupShape = v; syrupLoc = loc; syrupW = tpl.Width; syrupH = tpl.Height; }
                        }
                        compared += locTpls.Count;

                        if (syrupShape > bestScore && syrupW > 0 && syrupH > 0 && colorFrame != null)
                        {
                            var syrupRoi = new Rect(syrupLoc.X, syrupLoc.Y, syrupW, syrupH);
                            var (syrupKey, syrupRatio, ratios) = ClassifyByHue(colorFrame, syrupRoi, SyrupColorBands);
                            if (syrupKey != null && syrupRatio >= MinHueRatio)
                            {
                                bestKey = syrupKey;
                                bestScore = syrupShape;   // 接受/复核看“形状分”，颜色只决定“哪种糖浆”
                                foreach (var r in ratios)
                                {
                                    slotDetail.Add($"{r.Key}色相={r.Ratio:F3}");
                                    // 正确糖浆给形状分（高），其余给各自色相占比（低），供真值表约束修正取最高分合法项
                                    allScores[r.Key] = r.Key == syrupKey ? Math.Max(syrupShape, r.Ratio) : r.Ratio;
                                }
                                Debug($"[识别][色相] {rowName} 槽{i + 1} 糖浆形状分={syrupShape:F3} | {string.Join("  ", ratios.Select(r => $"{r.Key}={r.Ratio:F3}"))} | 判定={bestKey}");
                            }
                        }
                    }
                }

                result.SlotIcons[i] = bestKey;
                result.SlotScores[i] = bestScore;
                string cat = i == 0 ? "豆" : i == 1 ? "杯/基础配料/糖浆/雪顶" : "基础配料/糖浆/雪顶";
                // info 汇总：当前阈值下匹配到哪些/没匹配到哪些，一眼看全
                Debug($"[识别] {rowName} 槽{i + 1}({cat}) 阈值 接受≥{accept:F2}/复核≥{review:F2} | " +
                     $"各模板: {string.Join("  ", slotDetail)} | 最佳={bestKey}({bestScore:F3})");
                if (bestScore >= accept)
                {
                    result.AcceptedSlots++;
                    int id = manifest.ToId(bestKey);
                    if (bestKey.StartsWith("bean_")) beanIds.Add(id);
                    else if (bestKey.StartsWith("cup_")) cupIds.Add(id);
                    else if (bestKey.StartsWith("addins_")) addinIds.Add(id);
                    Debug($"[识别] {rowName} 槽{i + 1}({cat}) 识别到 {bestKey}（得分 {bestScore:F3}，比对 {compared} 张）→ ID {id}");
                }
                else if (bestScore >= review)
                {
                    result.SlotEmpty[i] = true;
                    Debug($"[识别] {rowName} 槽{i + 1}({cat}) 复核：最佳 {bestKey} 得分 {bestScore:F3} 在 {review:F3}~{accept:F3}，暂不采用");
                }
                else
                {
                    result.SlotEmpty[i] = true;
                    Debug($"[识别] {rowName} 槽{i + 1}({cat}) 没识别到：最佳 {bestKey} 得分 {bestScore:F3} < {review:F3}（比对 {compared} 张）");
                }
            }

            // 头像槽：只测金色环占比 → 当前客户标记（不认是谁）。必须传彩色帧，灰度无法测 HSV 金色。
            bool hasCustomer = DetectCustomerRing(frame, roi.AvatarSlotCenter);
            Debug($"[识别] 头像槽金色环：{(hasCustomer ? "识别到当前客户" : "没识别到当前客户")}");

            var demand = new CoffeeOrderDemand
            {
                BeanId = beanIds.FirstOrDefault(),
                CupId = cupIds.FirstOrDefault(),
                AddInsIds = addinIds.Distinct().OrderBy(x => x).ToList(),
                HeadIcon = hasCustomer ? "current" : ""
            };
            result.Demand = demand;

            // 第5步 真值表：过 101 组合才输出需求向量
            NormalizeTypo(demand);
            result.IsLegal = RoiCatalog.OrderIndex.IsLegal(demand);

            // 真值表约束修正：豆/杯可信、配料瓶型几乎同形（香草/榛果/焦糖分不开）时，
            // 取"与已认豆杯一致 + 配料个数一致 + 每个配料都有可信分"的合法组合里平均分最高那条。
            // 游戏不会刷不存在的组合，"读出来不合法"基本等于配料读错，倒推比直接报错停更合理。
            bool anyCupAccepted = false;
            for (int i = 1; i < 4; i++)
                if (result.SlotScores[i] >= accept && result.SlotIcons[i] != null &&
                    result.SlotIcons[i].StartsWith("cup_", StringComparison.OrdinalIgnoreCase))
                    anyCupAccepted = true;
            if (!result.IsLegal && result.AcceptedSlots > 0 && demand.BeanId != 0 && (demand.CupId != 0 || !anyCupAccepted))
            {
                int addinCount = 0;
                for (int i = 1; i < 4; i++)
                    if (result.SlotScores[i] >= accept && result.SlotIcons[i] != null &&
                        result.SlotIcons[i].StartsWith("addins_", StringComparison.OrdinalIgnoreCase))
                        addinCount++;

                if (addinCount > 0)
                {
                    var addinScoreById = new Dictionary<int, double>();
                    foreach (var kv in allScores)
                    {
                        if (!kv.Key.StartsWith("addins_", StringComparison.OrdinalIgnoreCase)) continue;
                        int id = manifest.ToId(kv.Key);
                        if (id <= 0) continue;
                        if (!addinScoreById.TryGetValue(id, out double old) || kv.Value > old)
                            addinScoreById[id] = kv.Value;
                    }

                    // 已知局限（本轮不修，用户确认概率低、可接受）：真实两配料只 accepted 一个时，addinCount=1
                    // 可能被修成单配料的合法单（日志打"真值表约束修正"，可人工核对）。
                    string before = RoiCatalog.OrderIndex.Describe(demand);
                    if (RoiCatalog.OrderIndex.TryRepairAddins(demand.BeanId, demand.CupId, addinCount,
                            addinScoreById, review, out var fixedAddins, out double avg))
                    {
                        demand.AddInsIds = fixedAddins.OrderBy(x => x).ToList();
                        if (RoiCatalog.OrderIndex.IsLegal(demand))
                        {
                            result.IsLegal = true;
                            Info($"[识别] 真值表约束修正：{before} → {RoiCatalog.OrderIndex.Describe(demand)}" +
                                 $"（配料平均分 {avg:F3}，按 101 组合取最高分合法项）");
                        }
                    }
                }
            }

            // 兜底：零有效项 = 空栏/滑入过渡帧，绝不能当"合法订单"往下传。
            // 真值表里确实有 [0,0,[]] 这条（6 个订单号），单靠真值表会把"什么都没读到"骗成合法。
            if (result.AcceptedSlots == 0) result.IsLegal = false;
            result.Note = result.IsLegal
                ? "合法订单 " + RoiCatalog.OrderIndex.Describe(demand)
                : "非法/未知组合（不在101真值表） " + RoiCatalog.OrderIndex.Describe(demand);

            if (result.IsLegal) Info($"[识别] 识别到合法订单（接受槽 {result.AcceptedSlots}/4）→ 输出需求向量: " + result.Note);
            else Debug("[识别] 没识别到有效订单（真值表拒收）: " + result.Note);
            return result;
        }

        /// <summary>
        /// 同形异色物品的颜色判定：在 roi 内按多组 HSV 色相带各算一次占比，取占比最大的键。
        /// 只比“哪种颜色最多”，不做绝对阈值——三色色相带互不重叠，正确颜色天然占比最高；
        /// 全部为 0（无彩色像素/ROI 无效）时返回 null，由调用方按“没识别到”处理。
        /// </summary>
        private static (string? Key, double BestRatio, (string Key, double Ratio)[] All) ClassifyByHue(
            Mat colorFrame, Rect roi,
            IReadOnlyList<(string Key, (int H, int S, int V) Low, (int H, int S, int V) High)> bands)
        {
            if (colorFrame == null || colorFrame.Empty() || colorFrame.Channels() < 3)
                return (null, 0, Array.Empty<(string, double)>());
            var area = roi.Intersect(new Rect(0, 0, colorFrame.Width, colorFrame.Height));
            if (area.Width <= 0 || area.Height <= 0)
                return (null, 0, Array.Empty<(string, double)>());

            var results = new (string Key, double Ratio)[bands.Count];
            string? best = null;
            double bestRatio = 0;
            for (int i = 0; i < bands.Count; i++)
            {
                double r = ColorMatcher.HsvRatio(colorFrame, area, bands[i].Low, bands[i].High);
                results[i] = (bands[i].Key, r);
                if (r > bestRatio) { bestRatio = r; best = bands[i].Key; }
            }
            return (best, bestRatio, results);
        }

        /// <summary>
        /// 槽内单尺度模板匹配：以槽中心对齐扩展搜索窗，返回 (是否可匹配, 全窗最高分, 命中点帧绝对坐标)。
        /// 只负责“定位 + 形状分”，不决定“哪种颜色”——同形异色物品的颜色交给 ClassifyByHue。
        /// </summary>
        private static (bool Ok, double MaxVal, Point MaxLoc) MatchOne(Mat src, Mat tpl, int cx, int cy, int slotW, int slotH)
        {
            int sw = Math.Max(slotW, tpl.Width) + 8;
            int sh = Math.Max(slotH, tpl.Height) + 8;
            int sx = Math.Max(0, Math.Min(cx - sw / 2, src.Width - sw));
            int sy = Math.Max(0, Math.Min(cy - sh / 2, src.Height - sh));
            if (sx + sw > src.Width || sy + sh > src.Height) return (false, 0, default);
            using var search = new Mat(src, new Rect(sx, sy, sw, sh));
            if (tpl.Width > search.Width || tpl.Height > search.Height) return (false, 0, default);
            using var res = new Mat();
            Cv2.MatchTemplate(search, tpl, res, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(res, out _, out double maxVal, out _, out Point maxLoc);
            return (true, maxVal, new Point(sx + maxLoc.X, sy + maxLoc.Y));
        }

        /// <summary>向中心收缩 ROI：避开槽框与相邻槽 ~10px 的重叠区和图标描边，减少色相统计污染。</summary>
        private static Rect InsetRoi(Rect r, double ratio = 0.15)
        {
            int dx = Math.Max(4, (int)(r.Width * ratio));
            int dy = Math.Max(4, (int)(r.Height * ratio));
            int w = r.Width - dx * 2, h = r.Height - dy * 2;
            if (w <= 4 || h <= 4) return r;
            return new Rect(r.X + dx, r.Y + dy, w, h);
        }

        /// <summary>头像槽金色环 HSV(H20-40,S&gt;100,V&gt;120) 占比 &gt;10% = 当前客户。不认是谁。</summary>
        private bool DetectCustomerRing(Mat gray, int[] center)
        {
            var cfg = RoiCatalog.Roi.OrderBar.AvatarGoldRing;
            if (center == null || center.Length < 2) return false;
            int half = 64; // 头像槽固定半宽（图标尺度）；颜色阈值走配置
            int x0 = Math.Max(0, center[0] - half), y0 = Math.Max(0, center[1] - half);
            int w = Math.Min(half * 2, gray.Width - x0), h = Math.Min(half * 2, gray.Height - y0);
            if (w <= 4 || h <= 4) return false;
            // 金色环判据走 ColorMatcher：源帧单通道（无色彩信息）时其内部直接返回 0 占比。
            using var src = new Mat(gray, new Rect(x0, y0, w, h));
            double ratio = ColorMatcher.HsvRatio(src, new Rect(0, 0, w, h),
                (cfg.HMin, cfg.SMin, cfg.VMin), (cfg.HMax, 255, 255));
            Debug($"[识别] 头像金色环占比 {ratio:F3} (阈值 {cfg.RatioThreshold:F2})");
            return ratio > cfg.RatioThreshold;
        }

        /// <summary>修正真值表里记录的宠物 typo（如 3630004→33630004）。</summary>
        private static void NormalizeTypo(CoffeeOrderDemand demand)
        {
            for (int i = 0; i < demand.AddInsIds.Count; i++)
            {
                demand.AddInsIds[i] = demand.AddInsIds[i] switch
                {
                    3630004 => 33630004,
                    336300013 => 33630001,
                    _ => demand.AddInsIds[i]
                };
            }
        }

        /// <summary>
        /// 便宜统计一行里有几个非空槽（只做 Canny 边缘密度，不跑模板匹配）。
        /// 用于选行：交付后第二位升上来，哪行有货就读哪行。
        /// </summary>
        private static int CountOccupiedSlots(Mat gray, CustomerRowRoi row, int skipRight,
            int cannyLow, int cannyHigh, double emptyTh)
        {
            int count = 0;
            var rects = new[] { row.Slot1Bean, row.Slot2CupOrBase, row.Slot3SyrupOrBase, row.Slot4Snowcap };
            for (int i = 0; i < rects.Length; i++)
            {
                int[]? r = rects[i];
                if (r == null || r.Length < 4) continue;
                int x1 = Math.Max(0, r[0]), y1 = Math.Max(0, r[1]);
                int w = Math.Min(r[2] - x1, gray.Width - x1);
                int h = Math.Min(r[3] - y1, gray.Height - y1);
                if (w <= 4 || h <= 4) continue;
                using var slot = new Mat(gray, new Rect(x1, y1, w, h));
                double d = EdgeDensity(slot, i == 3 ? skipRight : 0, cannyLow, cannyHigh);
                if (d >= emptyTh) count++;
            }
            return count;
        }

        /// <summary>边缘密度：Canny(low,high) 后非零像素占比。</summary>
        private static double EdgeDensity(Mat gray, int skipRightPx, int low, int high)
        {
            int cols = Math.Max(1, gray.Width - skipRightPx);
            using var roi = new Mat(gray, new Rect(0, 0, cols, gray.Height));
            using var edges = new Mat();
            Cv2.Canny(roi, edges, low, high);
            return (double)Cv2.CountNonZero(edges) / Math.Max(1, roi.Width * roi.Height);
        }
    }
}
