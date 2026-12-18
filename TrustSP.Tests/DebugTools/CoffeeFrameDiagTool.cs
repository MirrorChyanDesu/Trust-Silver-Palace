using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;
using TrustSP.Helpers.Activity;
using TrustSP.Services.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Tests.DebugTools
{
    /// <summary>
    /// 咖啡工坊「单帧识别日志」离线诊断——当前验收门的唯一产物。
    /// 不依赖游戏/截图器：吃一张实机截图（带标题栏或纯客户区都行），缩放到 1920x1080 客户区，
    /// 喂给真实的 EntryDetectionService / OrderRecognitionService，把三层日志逐条同步写进
    /// Logs/CoffeeFrameDiag_yyyyMMdd_HHmmss.log 并打到控制台。
    /// 用法：ProgramTest --coffee-frame &lt;截图路径&gt;
    /// 目的：让验收方一眼看出识别失败是"架构性"（模板/ROI/管线错）还是"标定/画面"问题。
    /// </summary>
    public static class CoffeeFrameDiagTool
    {
        private const int ClientW = 1920, ClientH = 1080;
        private const int TitleBarPx = 30; // 带标题栏截图顶部需裁掉的高度

        public static int Run(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            string imgPath = args.Length > 1 ? args[1] : "";
            if (string.IsNullOrWhiteSpace(imgPath) || !File.Exists(imgPath))
            {
                Console.WriteLine("[咖啡单帧] 用法: --coffee-frame <截图路径>");
                return 1;
            }

            // 独立日志文件（与通用 Log_*.txt 分离，验收只认这份）
            string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, $"CoffeeFrameDiag_{DateTime.Now:yyyyMMdd_HHmmss}.log");
            var sink = new FileLogSink(logFile);

            sink.Info("========== 咖啡工坊 · 单帧识别日志（离线诊断）==========");
            sink.Info($"截图: {imgPath}");
            sink.Info($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            try
            {
                // 1) 加载真实资源（RoiCatalog 从 Assets/CoffeeWorkshop/Data 读）
                RoiCatalog.Load(sink);
                if (!RoiCatalog.IsLoaded)
                {
                    sink.Error("RoiCatalog 加载失败 → 属架构性 resource 问题，验收不通过");
                    return 2;
                }
                var templates = new TemplateLoader(sink);
                templates.LoadAll();

                // 2) 读图 → 还原到 1920x1080 客户区
                using var raw = Cv2.ImRead(imgPath, ImreadModes.Color);
                if (raw.Empty()) { sink.Error("截图读取失败（路径/格式）"); return 2; }
                sink.Info($"原图: {raw.Width}x{raw.Height}");

                using var client = ToClientFrame(raw, sink);
                sink.Info($"客户区: {client.Width}x{client.Height}（ROI 坐标基准）");

                // 3) 真实识别服务
                var entry = new EntryDetectionService(templates, sink);
                var recog = new OrderRecognitionService(templates, sink);

                sink.Info("---- 第1层：入口检测（Det/IsEntered）----");
                var det = entry.Detect(client);
                bool entered = entry.IsEntered(client);

                // 第1.5层：页面判定——"是不是豆杯第一页 / 是不是基础配料页"。
                // 这是 20:38 那轮卡死的现场判据：豆杯已选完、游戏自己翻到配料页，
                // 旧的 0.55 锚点阈值把配料页误判成豆杯页 → 去点豆 → 找图 0.658 拒点 → 重置循环 → 停。
                sink.Info("---- 第1.5层：页面判定（豆杯页 / 基础配料页）----");
                bool isBeanPage = WorkshopAutomationService.IsBeanCupPage(client, templates, sink.Info);
                bool isAddinsPage = WorkshopAutomationService.IsAddinsPage(client, templates, sink.Info);
                sink.Info($"  判定结果：豆杯第一页={isBeanPage}  基础配料页={isAddinsPage}");

                sink.Info("---- 第2层：订单栏逐槽识别（判空→模板打分→ID→真值表）----");
                var r = recog.Parse(client);

                // 第2.3层：订单栏槽匹配·尺度试探——订单栏图标与模板可能不是同一 UI 缩放，
                // 单尺度 CCoeffNormed 会虚低（豆槽长期在 0.45~0.55 复核带就是典型）。
                // 这一层对每个槽逐模板试 0.40~1.15 倍，给出"最佳分 + 对应尺度"，用来判断要不要给订单栏加多尺度。
                sink.Info("---- 第2.3层：订单栏槽匹配·尺度试探（判断是否模板缩放不匹配）----");
                DumpOrderSlotScaleProbe(client, templates, sink);

                // 第2.5层：全图搜索每模板最高分与位置——用来判断"是阈值问题还是框位问题"
                // 若某模板在别处得分远高于框内得分 → 说明实测框没框住目标，需要重标坐标。
                sink.Info("---- 第2.5层：全图搜索（每模板最高分@位置，对照框内得分）----");
                DumpGlobalSearch(client, templates, sink);

                // 第2.6层：选中圆圈认账模板——对照「带标题栏原图」vs「裁标题栏客户区」的全图最高分位置，
                // 证明之前"顶部 0.98 误匹配"是否来自 QQ 截图标题栏；并给出 panelA 六格内得分。
                sink.Info("---- 第2.6层：选中圆圈认账模板（带标题栏原图 vs 裁标题栏客户区）----");
                DumpSelectedDotCheck(raw, client, templates, sink);

                // 第2.7层：豆袋颜色采样——三种豆袋形状相同只有颜色不同，灰度模板分不开，
                // 输出模板主色 + 客户栏各豆槽主色，验证「按颜色判豆」可行性。
                sink.Info("---- 第2.7层：豆袋颜色采样（模板主色 vs 客户槽主色）----");
                DumpBeanColors(client, templates, sink);

                // 第2.8层：制作面板「找图点击」预演——验证新逻辑能否在真实画面上定位到每个选项格，
                // 以及定位出来的中心是否落在 roi.json 标定中心附近（偏差过大说明面板位移/模板不匹配）。
                sink.Info("---- 第2.8层：制作面板找图定位（新点击逻辑预演）----");
                DumpPanelLocate(client, templates, sink);

                // 第2.9层：牛奶打发判据（判断色带 efcf8a + 指针色 fff5c4 是否重合、CoffeeBean 是否出现）
                sink.Info("---- 第2.9层：牛奶打发判据预演（色带/指针/下一位客人）----");
                DumpFrothCheck(client, templates, sink);

                // 4) 结论汇总（验收看这段）
                sink.Info("========== 验收结论 ==========");
                sink.Info($"入口: {det.Kind}（得分 {det.Score:F3}，模板 {det.TemplateKey}，命中中心={fmt(det.HitCenter)}）");
                sink.Info($"进场: {(entered ? "已进场" : "未进场")}");
                for (int i = 0; i < r.SlotIcons.Length; i++)
                    sink.Info($"  槽{i + 1}: {(r.SlotEmpty[i] ? "[空]" : "[有货]")} 图标={r.SlotIcons[i]} 得分={r.SlotScores[i]:F3}");
                sink.Info($"需求向量: {(r.Demand == null ? "无" : r.Demand.ToString())}");
                sink.Info($"真值表: {(r.IsLegal ? "合法" : "拒收")} — {r.Note}");
                sink.Info("========== 日志结束 ==========");

                Console.WriteLine($"\n[咖啡单帧] 日志已写入: {logFile}");
                Console.WriteLine($"[咖啡单帧] 结论: 入口={det.Kind} 进场={entered} 订单合法={r.IsLegal}（{r.Note}）");
                return 0;
            }
            catch (Exception ex)
            {
                sink.Error($"诊断异常: {ex}");
                return 3;
            }
            finally
            {
                sink.Flush();
                Console.WriteLine($"\n[咖啡单帧] 日志文件: {logFile}");
            }
        }

        private static void DumpFrothCheck(Mat client, TemplateLoader templates, FileLogSink sink)
        {
            var cfg = RoiCatalog.Roi.Froth;
            if (cfg == null || cfg.JudgeRect == null || cfg.JudgeRect.Length < 4)
            {
                sink.Info("  roi.json 里没有 froth 段 → 跳过");
                return;
            }
            sink.Info($"  判断区=[{string.Join(",", cfg.JudgeRect)}] 颜色 {cfg.JudgeColor} | 指针区=[{string.Join(",", cfg.PointerRect)}] 颜色 {cfg.PointerColor} 容差 {cfg.ColorTolerance}");

            var svc = new MilkFrothService(sink, templates);
            var r = svc.Read(client);
            sink.Info($"  判断色带: {(r.JudgeFound ? $"命中 y={r.JudgeY1}~{r.JudgeY2}" : "未命中")}");
            sink.Info($"  指针色:   {(r.PointerFound ? $"命中 y={r.PointerY1}~{r.PointerY2}" : "未命中")}");
            sink.Info($"  重合判定: {(r.Overlap ? "重合 → 会按一次空格" : "未重合 / 缺一")}");
            sink.Info($"  下一位客人(CoffeeBean @[{string.Join(",", cfg.NextCustomerRect)}]): {(svc.NextCustomerVisible(client) ? "命中" : "未命中")}");
        }

        /// <summary>
        /// 「找图点击」预演：对每个面板选项键跑 PanelVerificationService 的定位逻辑，
        /// 打印命中框/中心/得分，并与 roi.json 标定中心对比（Δ 大了就说明固定坐标该退休了）。
        /// </summary>
        private static void DumpPanelLocate(Mat client, TemplateLoader templates, FileLogSink sink)
        {
            var roi = PanelVerificationService.LocateRoi(client.Width, client.Height);
            sink.Info($"  找图区 roi=({roi.X},{roi.Y},{roi.X + roi.Width},{roi.Y + roi.Height})");

            var calibrated = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            var a = RoiCatalog.Roi.PanelA;
            foreach (var kv in a.Beans) calibrated["bean_" + kv.Key] = kv.Value;
            foreach (var kv in a.Cups) calibrated["cup_" + kv.Key] = kv.Value;
            var b = RoiCatalog.Roi.PanelB;
            foreach (var kv in b.Base) calibrated["addins_" + kv.Key] = kv.Value;
            foreach (var kv in b.Syrup) calibrated["addins_" + kv.Key] = kv.Value;
            calibrated["addins_snowcap"] = b.Snowcap;

            string[] keys = {
                "bean_fruit", "bean_wine", "bean_wood",
                "cup_small", "cup_medium", "cup_large",
                "addins_milk", "addins_ice", "addins_hotwater",
                "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_snowcap"
            };

            foreach (var key in keys)
            {
                bool color = PanelVerificationService.IsColorKey(key);
                var tpls = color ? templates.GetPanelColor(key) : templates.GetPanel(key);
                if (tpls.Count == 0) { sink.Info($"  {key,-16} 模板未加载"); continue; }

                bool ok = PanelVerificationService.LocateInFrame(client, tpls, color, roi, out var rect, out double score);
                if (!ok) { sink.Info($"  {key,-16} 未命中"); continue; }

                int cx = (rect[0] + rect[2]) / 2, cy = (rect[1] + rect[3]) / 2;
                string delta = "";
                if (calibrated.TryGetValue(key, out var cr) && cr.Length >= 4)
                {
                    int kx = (cr[0] + cr[2]) / 2, ky = (cr[1] + cr[3]) / 2;
                    delta = $" Δ=({cx - kx:+0;-0;0},{cy - ky:+0;-0;0})";
                }
                string flag = score >= PanelVerificationService.LocateMinScore ? "→ 会点" : "→ 分低，不点";
                sink.Info($"  {key,-16} {score:F3} 框=({rect[0]},{rect[1]},{rect[2]},{rect[3]}) 中心=({cx},{cy}){delta} {flag}");

                // 低分时做一次多尺度试探：如果放大/缩小后分数明显上去，说明模板是"源资产"而非 1080P 实拍，
                // 找图必须带尺度扫描（这直接决定要不要改成多尺度匹配）。
                if (score < 0.75) DumpScaleProbe(client, tpls, color, roi, key, sink);
            }
        }

        private static void DumpScaleProbe(Mat client, IReadOnlyList<Mat> tpls, bool color, OpenCvSharp.Rect roi, string key, FileLogSink sink)
        {
            using var img = new Mat();
            if (color)
            {
                if (client.Channels() == 4) Cv2.CvtColor(client, img, ColorConversionCodes.BGRA2BGR);
                else if (client.Channels() == 1) Cv2.CvtColor(client, img, ColorConversionCodes.GRAY2BGR);
                else client.CopyTo(img);
            }
            else
            {
                if (client.Channels() > 1) Cv2.CvtColor(client, img, ColorConversionCodes.BGR2GRAY);
                else client.CopyTo(img);
            }
            using var area = new Mat(img, roi);

            double best = 0; double bestScale = 1; Point bestLoc = default; OpenCvSharp.Size bestSize = default;
            foreach (var tpl in tpls)
            {
                if (tpl.Channels() != area.Channels()) continue;
                for (double s = 0.6; s <= 1.35; s += 0.05)
                {
                    int tw = (int)Math.Round(tpl.Width * s), th = (int)Math.Round(tpl.Height * s);
                    if (tw < 12 || th < 12 || tw > area.Width || th > area.Height) continue;
                    using var scaled = new Mat();
                    Cv2.Resize(tpl, scaled, new OpenCvSharp.Size(tw, th), 0, 0, InterpolationFlags.Area);
                    using var res = new Mat();
                    Cv2.MatchTemplate(area, scaled, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out double v, out _, out Point loc);
                    if (v > best) { best = v; bestScale = s; bestLoc = loc; bestSize = new OpenCvSharp.Size(tw, th); }
                }
            }
            if (best <= 0) { sink.Info($"      ↳ 尺度试探: 无结果"); return; }
            int x = roi.X + bestLoc.X, y = roi.Y + bestLoc.Y;
            sink.Info($"      ↳ 尺度试探: 最高 {best:F3} @scale {bestScale:F2} 框=({x},{y},{x + bestSize.Width},{y + bestSize.Height}) 中心=({x + bestSize.Width / 2},{y + bestSize.Height / 2})");
            _ = key;
        }

        /// <summary>
        /// 订单栏逐槽的「模板尺度试探」：订单栏图标若与模板不是同一 UI 缩放，
        /// 单尺度 CCoeffNormed 会虚低（豆槽长期卡在 0.45~0.55 复核带就是典型症状）。
        /// 这里按槽把每张模板试 0.40~1.15 倍，输出最佳分与对应尺度。
        /// </summary>
        private static void DumpOrderSlotScaleProbe(Mat client, TemplateLoader templates, FileLogSink sink)
        {
            using var gray = new Mat();
            if (client.Channels() > 1) Cv2.CvtColor(client, gray, ColorConversionCodes.BGR2GRAY);
            else client.CopyTo(gray);
            using var bgr = new Mat();
            if (client.Channels() == 4) Cv2.CvtColor(client, bgr, ColorConversionCodes.BGRA2BGR);
            else if (client.Channels() == 1) Cv2.CvtColor(client, gray, ColorConversionCodes.GRAY2BGR);
            else client.CopyTo(bgr);

            var row = RoiCatalog.Roi.OrderBar.CustomerSlots.First;
            string[] slotKeys =
            {
                "bean_fruit|bean_wine|bean_wood",
                "cup_small|cup_medium|cup_large|addins_milk|addins_ice|addins_hotwater",
                "addins_vanilla|addins_hazelnut|addins_caramel|addins_milk|addins_ice|addins_hotwater",
                "addins_snowcap"
            };

            for (int i = 0; i < 4 && i < slotKeys.Length; i++)
            {
                var slotRect = row.ByIndex(i);
                if (slotRect == null || slotRect.Length < 4) continue;
                int x1 = Math.Max(0, slotRect[0]), y1 = Math.Max(0, slotRect[1]);
                int w = Math.Min(slotRect[2] - slotRect[0], gray.Width - x1);
                int h = Math.Min(slotRect[3] - slotRect[1], gray.Height - y1);
                if (w <= 4 || h <= 4) continue;
                int cx = x1 + w / 2, cy = y1 + h / 2;
                sink.Info($"  槽{i + 1} rect=[{x1},{y1},{x1 + w},{y1 + h}] 中心=({cx},{cy})");

                foreach (var key in slotKeys[i].Split('|'))
                {
                    // 豆槽生产链路走彩色模板，另外单独试一遍，才能判断"是尺度问题还是灰/彩通道问题"
                    Probe(key, false, i);
                    if (i == 0) Probe(key, true, i);
                }
            }

            void Probe(string key, bool useColor, int slotIdx)
            {
                var src = useColor ? bgr : gray;
                var tpls = useColor ? templates.GetColor(key) : templates.Get(key);
                if (tpls.Count == 0) { if (useColor) sink.Info($"    {key,-16} 彩色模板未加载"); return; }
                var rects = row.ByIndex(slotIdx);
                if (rects == null || rects.Length < 4) return;
                int sx1 = Math.Max(0, rects[0]), sy1 = Math.Max(0, rects[1]);
                int sw0 = Math.Min(rects[2] - rects[0], src.Width - sx1);
                int sh0 = Math.Min(rects[3] - rects[1], src.Height - sy1);
                int ccx = sx1 + sw0 / 2, ccy = sy1 + sh0 / 2;

                double best = 0, bestScale = 0;
                int bw = 0, bh = 0, bx = 0, by = 0;
                foreach (var tpl in tpls)
                {
                    if (tpl.Empty()) continue;
                    int sw = Math.Max(sw0, tpl.Width) + 8, sh = Math.Max(sh0, tpl.Height) + 8;
                    int sx = Math.Max(0, Math.Min(ccx - sw / 2, src.Width - sw));
                    int sy = Math.Max(0, Math.Min(ccy - sh / 2, src.Height - sh));
                    if (sx + sw > src.Width || sy + sh > src.Height) continue;
                    using var search = new Mat(src, new Rect(sx, sy, sw, sh));
                    for (double s = 0.40; s <= 1.151; s += 0.05)
                    {
                        int tw = (int)Math.Round(tpl.Width * s), th = (int)Math.Round(tpl.Height * s);
                        if (tw < 12 || th < 12 || tw > search.Width || th > search.Height) continue;
                        using var scaled = new Mat();
                        Cv2.Resize(tpl, scaled, new OpenCvSharp.Size(tw, th), 0, 0, InterpolationFlags.Area);
                        using var res = new Mat();
                        Cv2.MatchTemplate(search, scaled, res, TemplateMatchModes.CCoeffNormed);
                        Cv2.MinMaxLoc(res, out _, out double v, out _, out Point loc);
                        if (v > best)
                        {
                            best = v; bestScale = s;
                            bw = tw; bh = th; bx = sx + loc.X; by = sy + loc.Y;
                        }
                    }
                }
                if (best <= 0) { sink.Info($"    {key,-16} {(useColor ? "[彩]" : "[灰]")} 无结果"); return; }
                sink.Info($"    {key,-16} {(useColor ? "[彩]" : "[灰]")} 最佳 {best:F3} @scale {bestScale:F2} 框=({bx},{by},{bw}x{bh}) 中心=({bx + bw / 2},{by + bh / 2})");
            }
        }

        /// <summary>全图搜索每个订单栏模板的最高分位置：判断"框位错"还是"阈值高"的关键对照。</summary>
        private static void DumpGlobalSearch(Mat client, TemplateLoader templates, FileLogSink sink)
        {
            string[] keys = {
                "bean_fruit", "bean_wine", "bean_wood",
                "cup_small", "cup_medium", "cup_large",
                "addins_milk", "addins_ice", "addins_hotwater",
                "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_snowcap"
            };
            sink.Info("  模板            全图最高分@位置         订单栏区(x<600,y<520)最高分@位置");
            using var gray = new Mat();
            if (client.Channels() > 1) Cv2.CvtColor(client, gray, ColorConversionCodes.BGR2GRAY);
            else client.CopyTo(gray);
            foreach (var key in keys)
            {
                foreach (var tpl in templates.Get(key))
                {
                    if (tpl.Width > gray.Width || tpl.Height > gray.Height) continue;
                    using var res = new Mat();
                    Cv2.MatchTemplate(gray, tpl, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out double gMax, out _, out Point gLoc);
                    int sw = Math.Min(600, res.Cols), sh = Math.Min(520, res.Rows);
                    using var sub = new Mat(res, new OpenCvSharp.Rect(0, 0, sw, sh));
                    Cv2.MinMaxLoc(sub, out _, out double oMax, out _, out Point oLoc);
                    sink.Info($"  {key,-16} {gMax:F3}@({gLoc.X},{gLoc.Y})" +
                             $"        {oMax:F3}@({oLoc.X},{oLoc.Y})");
                    break; // 每个键取第一张模板代表即可
                }
            }
        }

        /// <summary>
        /// 验证用户判断：认账圆圈模板本身的匹配分数，以及"顶部误匹配"是否来自标题栏。
        /// 做法：同一模板分别在【带标题栏原图】与【裁标题栏客户区】上全图搜索，对比最高分位置。
        /// 若带标题栏图最高分落在顶部 y≈0~30，而客户区图同一位置无高分 → 证明误匹配是标题栏所致，模板可靠。
        /// </summary>
        private static void DumpSelectedDotCheck(Mat raw, Mat client, TemplateLoader templates, FileLogSink sink)
        {
            string[] keys = { "1yixuanzhong", "yes" };
            foreach (var key in keys)
            {
                var tpls = templates.Get(key);
                if (tpls.Count == 0) { sink.Info($"  {key}: 模板未加载（go/ 目录缺文件?）"); continue; }
                var tpl = tpls[0];
                using var grayRaw = new Mat();
                using var grayCli = new Mat();
                if (raw.Channels() > 1) Cv2.CvtColor(raw, grayRaw, ColorConversionCodes.BGR2GRAY);
                else raw.CopyTo(grayRaw);
                if (client.Channels() > 1) Cv2.CvtColor(client, grayCli, ColorConversionCodes.BGR2GRAY);
                else client.CopyTo(grayCli);

                // 带标题栏原图全图最高分
                double rawMax = 0; Point rawLoc = default;
                if (tpl.Width <= grayRaw.Width && tpl.Height <= grayRaw.Height)
                {
                    using var res = new Mat();
                    Cv2.MatchTemplate(grayRaw, tpl, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out rawMax, out rawLoc, out _);
                }
                // 裁标题栏客户区全图最高分
                double cliMax = 0; Point cliLoc = default;
                if (tpl.Width <= grayCli.Width && tpl.Height <= grayCli.Height)
                {
                    using var res = new Mat();
                    Cv2.MatchTemplate(grayCli, tpl, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out cliMax, out cliLoc, out _);
                }

                bool rawTop = rawLoc.Y <= 35; // 原图里高分是否落在标题栏带
                sink.Info($"  【{key}】模板 {tpl.Width}x{tpl.Height}");
                sink.Info($"    带标题栏原图 {raw.Width}x{raw.Height}: 全图最高 {rawMax:F3}@({rawLoc.X},{rawLoc.Y}){(rawTop ? "  ← 顶部标题栏区(误匹配!)" : "")}");
                sink.Info($"    裁标题栏客户区 {client.Width}x{client.Height}: 全图最高 {cliMax:F3}@({cliLoc.X},{cliLoc.Y})");
                if (rawTop && rawMax > cliMax)
                    sink.Info($"    ✓ 结论: 顶部高分来自标题栏, 裁掉后消失 → 模板本身可靠, 不是判据问题");
                else
                    sink.Info($"    · 顶部并非唯一高分来源, 需结合格子内得分看");

                // 客户区内 panelA 六格逐个算最高分（用与 PanelVerificationService 相同的搜索窗逻辑）
                if (key == "1yixuanzhong")
                {
                    var beans = new (string, int[])[] {
                        ("果香", new[]{1446,205,1564,326}), ("清香", new[]{1590,199,1709,358}), ("木香", new[]{1735,206,1857,355}),
                        ("小杯", new[]{1449,436,1559,550}), ("中杯", new[]{1597,439,1708,555}), ("大杯", new[]{1737,430,1861,582}),
                    };
                    foreach (var (name, rect) in beans)
                    {
                        double s = TileScore(grayCli, rect, tpl, out Point loc);
                        sink.Info($"    格[{name}] rect=({rect[0]},{rect[1]},{rect[2]},{rect[3]}) 框内最高 {s:F3}@({loc.X},{loc.Y}) 阈值0.70{(s >= 0.70 ? " → 判定已选" : "")}");
                    }
                }
            }
        }

        /// <summary>与 PanelVerificationService.SelectedIconScore 一致的框内匹配逻辑。</summary>
        private static double TileScore(Mat gray, int[] tileRect, Mat tpl, out Point hit)
        {
            hit = default;
            int x1 = Math.Max(0, Math.Min(tileRect[0], gray.Width));
            int y1 = Math.Max(0, Math.Min(tileRect[1], gray.Height));
            int x2 = Math.Max(0, Math.Min(tileRect[2], gray.Width));
            int y2 = Math.Max(0, Math.Min(tileRect[3], gray.Height));
            int w = x2 - x1, h = y2 - y1;
            if (w <= 4 || h <= 4) return 0;
            int sw = Math.Max(w, tpl.Width) + 8, sh = Math.Max(h, tpl.Height) + 8;
            int cx = x1 + w / 2, cy = y1 + h / 2;
            int sx = Math.Max(0, Math.Min(cx - sw / 2, gray.Width - sw));
            int sy = Math.Max(0, Math.Min(cy - sh / 2, gray.Height - sh));
            if (sx + sw > gray.Width || sy + sh > gray.Height) return 0;
            using var search = new Mat(gray, new Rect(sx, sy, sw, sh));
            if (tpl.Width > search.Width || tpl.Height > search.Height) return 0;
            using var res = new Mat();
            Cv2.MatchTemplate(search, tpl, res, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(res, out _, out double best, out Point loc, out _);
            hit = new Point(sx + loc.X, sy + loc.Y);
            return best;
        }

        /// <summary>豆袋颜色采样：算模板与客户豆槽的高饱和像素均值 BGR，验证按颜色区分三种豆。</summary>
        private static void DumpBeanColors(Mat client, TemplateLoader templates, FileLogSink sink)
        {
            string[] keys = { "bean_fruit", "bean_wine", "bean_wood" };
            foreach (var key in keys)
            {
                var tpls = templates.Get(key);
                if (tpls.Count == 0) { sink.Info($"[豆色] 模板 {key} 未加载"); continue; }
                var c = DominantColor(tpls[0]);
                sink.Info($"[豆色] 模板 {key}: BGR=({c.Item1:F0},{c.Item2:F0},{c.Item3:F0})");
            }
            // 客户栏第一位豆槽（ROI first.slot1Bean）
            var roi = RoiCatalog.Roi.OrderBar.CustomerSlots.First.Slot1Bean;
            if (roi != null && roi.Length >= 4)
            {
                int x = Math.Max(0, roi[0]), y = Math.Max(0, roi[1]);
                int w = Math.Min(roi[2] - x, client.Width - x), h = Math.Min(roi[3] - y, client.Height - y);
                using var crop = new Mat(client, new Rect(x, y, w, h));
                var c = DominantColor(crop);
                sink.Info($"[豆色] 客户第一位豆槽 rect=[{string.Join(",", roi)}]: BGR=({c.Item1:F0},{c.Item2:F0},{c.Item3:F0})");
            }
        }

        /// <summary>区域内高饱和像素的 BGR 均值（排除灰/黑底）。返回 (B,G,R)。</summary>
        private static (double, double, double) DominantColor(Mat mat)
        {
            using var hsv = new Mat();
            if (mat.Channels() == 3) Cv2.CvtColor(mat, hsv, ColorConversionCodes.BGR2HSV);
            else if (mat.Channels() == 4) { using var bgr = new Mat(); Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR); Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV); }
            else return (0, 0, 0);
            double sb = 0, sg = 0, sr = 0; int n = 0;
            for (int y = 0; y < mat.Rows; y++)
                for (int x = 0; x < mat.Cols; x++)
                {
                    var h = hsv.At<Vec3b>(y, x);
                    if (h[1] < 60 || h[2] < 70) continue; // 低饱和/暗像素跳过
                    var p = mat.At<Vec3b>(y, x);
                    sb += p[0]; sg += p[1]; sr += p[2]; n++;
                }
            return n == 0 ? (0, 0, 0) : (sb / n, sg / n, sr / n);
        }

        private static string fmt(int[]? a) => a == null || a.Length < 2 ? "无" : $"({a[0]},{a[1]})";

        /// <summary>带标题栏(1920x1110)先裁顶部30px得客户区；缩放图直接 resize 到客户区。</summary>
        private static Mat ToClientFrame(Mat raw, FileLogSink sink)
        {
            Mat src = raw;
            // 判定带标题栏：高度明显大于宽度*0.5625(1080/1920) 且接近 +30
            int expectH = raw.Width * ClientH / ClientW;
            if (raw.Height > expectH + 10 && raw.Height <= expectH + 45)
            {
                int cut = raw.Height - expectH;
                sink.Info($"检测到标题栏约 {cut}px → 裁掉顶部");
                src = new Mat(raw, new Rect(0, cut, raw.Width, expectH));
            }
            var dst = new Mat();
            if (src.Width == ClientW && src.Height == ClientH) src.CopyTo(dst);
            else Cv2.Resize(src, dst, new OpenCvSharp.Size(ClientW, ClientH));
            if (src != raw) src.Dispose();
            return dst;
        }

        /// <summary>同步写文件的 ILogService：验收要的是"当场落盘"，不走通用日志的 3s 异步队列。</summary>
        private sealed class FileLogSink : ILogService
        {
            private readonly string _file;
            private readonly StreamWriter _sw;
            public event Action<string>? OnLogReceived;
            public bool IsEnabled { get; set; } = true;
            public bool VerboseEnabled { get; set; } = true;   // 诊断必须开 debug 层
            public bool TraceEnabled { get; set; }

            public FileLogSink(string file)
            {
                _file = file;
                _sw = new StreamWriter(file, false, System.Text.Encoding.UTF8) { AutoFlush = true };
            }

            private void Emit(string lvl, string msg)
            {
                if (!IsEnabled) return;
                string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{lvl}] {msg}";
                _sw.WriteLine(line);
                OnLogReceived?.Invoke(line);
                Console.WriteLine(line);
            }

            public void Log(string m) => Emit("INFO", m);
            public void LogDebug(string m) => Emit("DEBUG", m);
            public void LogInfo(string m) => Emit("INFO", m);
            public void LogWarning(string m) => Emit("WARN", m);
            public void LogError(string m) => Emit("ERROR", m);
            public void LogTrace(string m) => Emit("TRACE", m);
            public void LogCapture(string m) => Emit("CAPTURE", m);
            public int ClearLogFiles() => 0;
            public void Flush() => _sw.Flush();

            // 便捷别名（诊断脚本内直接用）
            public void Info(string m) => LogInfo(m);
            public void Error(string m) => LogError(m);
        }
    }
}
