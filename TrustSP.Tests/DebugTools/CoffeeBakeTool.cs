using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;
using TrustSP.Helpers.Activity;

namespace TrustSP.Tests.DebugTools
{
    /// <summary>
    /// 官方 512 原图 → 实机尺寸模板的「烘焙 + 拟合」工具。
    ///
    /// 背景：旧模板是把官方 512 图按"高度归一"裁出来的（每个都拉到高 98/126），
    /// 宽高比被改掉：瓶子被拉宽（hazelnut 43×98 应约 33×98）、vanilla 更离谱（78×111），
    /// 于是「香草模板带一大片深色背景」在别的瓶子上也能拿 0.88 假分，而豆袋只有 0.55。
    ///
    /// 这个工具做两件事：
    ///   1) fit  —— 拿真实截图反解官方图在屏幕上的实际渲染比例（对每张官方图扫 0.15~0.45 倍）；
    ///   2) bake —— 按指定比例从官方 512 原图（裁 alpha 包围盒 → 等比缩放 → 合成到底色）重出模板。
    ///
    /// 用法：
    ///   ProgramTest --coffee-bake fit  &lt;截图路径&gt; [官方图目录] [起始比例] [结束比例] [步长]
    ///   ProgramTest --coffee-bake bake &lt;输出目录&gt; &lt;订单栏比例&gt; [面板比例] [官方图目录]
    /// </summary>
    public static class CoffeeBakeTool
    {
        private const string DefaultOfficialDir = @"E:\TrustSP\jiebao\export\咖啡工坊\咖啡核心图标";

        /// <summary>键 → 官方原图相对路径（来自 p_coffeeingre / p_coffeeaddins 的 IconPath）。</summary>
        private static readonly Dictionary<string, string> SourceOf = new()
        {
            ["bean_fruit"]      = @"1_咖啡豆\T_Item_Coffee_Fruit_Flavored.png",
            ["bean_wine"]       = @"1_咖啡豆\T_Item_Coffee_Wine_Flavored.png",
            ["bean_wood"]       = @"1_咖啡豆\T_Item_Coffee_Wood_Flavored.png",
            ["cup_small"]       = @"3_杯子\T_Item_Coffee_Small_Cup.png",
            ["cup_medium"]      = @"3_杯子\T_Item_Coffee_Medium_Cup.png",
            ["cup_large"]       = @"3_杯子\T_Item_Coffee_Large_Cup.png",
            ["addins_milk"]     = @"2_配料\T_ItemLarge_General_14200002.png",   // 33630001 牛奶
            ["addins_ice"]      = @"2_配料\T_Item_Coffee_Ice_Cube.png",         // 33630002 冰块
            ["addins_vanilla"]  = @"2_配料\T_Item_Coffee_Vanilla_Syrup.png",    // 33630003
            ["addins_hazelnut"] = @"2_配料\T_Item_Coffee_Hazelnut_Syrup.png",   // 33630004
            ["addins_caramel"]  = @"2_配料\T_Item_Coffee_Caramel_Syrup.png",    // 33630005
            ["addins_hotwater"] = @"2_配料\T_Item_Coffee_Hot_Water.png",        // 33630007
            ["addins_snowcap"]  = @"2_配料\T_Item_Coffee_Snow_Cap.png"          // 33630008
        };

        private static readonly string[] Slot1Keys = { "bean_fruit", "bean_wine", "bean_wood" };
        private static readonly string[] Slot2Keys = { "cup_small", "cup_medium", "cup_large", "addins_milk", "addins_ice", "addins_hotwater" };
        private static readonly string[] Slot3Keys = { "addins_vanilla", "addins_hazelnut", "addins_caramel", "addins_milk", "addins_ice", "addins_hotwater" };
        private static readonly string[] Slot4Keys = { "addins_snowcap" };

        private const int ClientW = 1920, ClientH = 1080;
        private static readonly Scalar BgColor = new(18, 21, 26);   // BGR ≈ (26,21,18) RGB

        public static int Run(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("[烘焙] 用法: --coffee-bake fit <截图> [官方目录] | --coffee-bake bake <输出目录> <订单栏比例> [面板比例] [官方目录]");
                return 1;
            }

            string mode = args[1].ToLowerInvariant();
            try
            {
                if (mode == "fit") return RunFit(args);
                if (mode == "bake") return RunBake(args);
                Console.WriteLine($"[烘焙] 未知模式: {mode}");
                return 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[烘焙] 失败: {ex.Message}");
                return 2;
            }
        }

        // ═══════════════ fit：反解实机渲染比例 ═══════════════

        private static int RunFit(string[] args)
        {
            string shot = args[2];
            string officialDir = args.Length > 3 && !double.TryParse(args[3], out _) ? args[3] : DefaultOfficialDir;
            double from = args.Length > 4 ? double.Parse(args[4]) : 0.15;
            double to = args.Length > 5 ? double.Parse(args[5]) : 0.45;
            double step = args.Length > 6 ? double.Parse(args[6]) : 0.01;

            if (!File.Exists(shot)) { Console.WriteLine($"[烘焙] 截图不存在: {shot}"); return 1; }
            RoiCatalog.Load(new ConsoleLog());
            if (!RoiCatalog.IsLoaded) { Console.WriteLine("[烘焙] roi.json 加载失败"); return 1; }

            using var raw = Cv2.ImRead(shot, ImreadModes.Color);
            using var client = ToClientFrame(raw);
            using var gray = ToGray(client);

            Console.WriteLine($"[烘焙] 拟合 {Path.GetFileName(shot)}  {client.Width}x{client.Height}  比例 {from:F2}~{to:F2} 步长 {step:F2}");
            var row = RoiCatalog.Roi.OrderBar.CustomerSlots.First;
            string[][] slotKeys = { Slot1Keys, Slot2Keys, Slot3Keys, Slot4Keys };

            for (int slot = 0; slot < 4; slot++)
            {
                var rect = row.ByIndex(slot);
                if (rect == null || rect.Length < 4) continue;
                int x1 = Math.Max(0, rect[0]), y1 = Math.Max(0, rect[1]);
                int w = Math.Min(rect[2] - rect[0], gray.Width - x1);
                int h = Math.Min(rect[3] - rect[1], gray.Height - y1);
                if (w <= 4 || h <= 4) continue;
                int cx = x1 + w / 2, cy = y1 + h / 2;
                Console.WriteLine($"  槽{slot + 1} rect=[{x1},{y1},{x1 + w},{y1 + h}]");

                foreach (var key in slotKeys[slot])
                {
                    double best = 0, bestS = 0;
                    int bw = 0, bh = 0, bx = 0, by = 0;
                    for (double s = from; s <= to + 1e-9; s += step)
                    {
                        using var tpl = BakeOne(officialDir, key, s);
                        if (tpl == null || tpl.Empty()) continue;
                        int sw = Math.Max(w, tpl.Width) + 8, sh = Math.Max(h, tpl.Height) + 8;
                        int sx = Math.Max(0, Math.Min(cx - sw / 2, gray.Width - sw));
                        int sy = Math.Max(0, Math.Min(cy - sh / 2, gray.Height - sh));
                        if (sx + sw > gray.Width || sy + sh > gray.Height) continue;
                        using var search = new Mat(gray, new Rect(sx, sy, sw, sh));
                        using var tplGray = ToGray(tpl);
                        using var res = new Mat();
                        Cv2.MatchTemplate(search, tplGray, res, TemplateMatchModes.CCoeffNormed);
                        Cv2.MinMaxLoc(res, out _, out double v, out _, out Point loc);
                        if (v > best)
                        {
                            best = v; bestS = s;
                            bw = tpl.Width; bh = tpl.Height;
                            bx = sx + loc.X; by = sy + loc.Y;
                        }
                    }
                    if (best <= 0) { Console.WriteLine($"    {key,-17} 无结果（官方图缺失？）"); continue; }
                    double colorBest = FitColor(client, officialDir, key);
                    Console.WriteLine($"    {key,-17} 最佳 {best:F3} @scale {bestS:F2} 模板={bw}x{bh} 框=({bx},{by},{bw}x{bh}) 中心=({bx + bw / 2},{by + bh / 2})  彩色峰值={colorBest:F3}");
                }
            }
            return 0;
        }

        // ═══════════════ bake：按比例重出模板 ═══════════════

        /// <summary>在订单栏区域做一次「彩色」峰值搜索，用来判断彩色匹配能否把三种糖浆分开（灰度下它们几乎同形）。</summary>
        private static double FitColor(Mat clientBgr, string officialDir, string key)
        {
            int x0 = Math.Max(0, Math.Min(100, clientBgr.Width - 20));
            int y0 = Math.Max(0, Math.Min(200, clientBgr.Height - 20));
            int w = Math.Min(520, clientBgr.Width - x0);
            int h = Math.Min(170, clientBgr.Height - y0);
            using var search = new Mat(clientBgr, new Rect(x0, y0, w, h));

            double best = 0;
            for (double s = 0.15; s <= 0.221; s += 0.01)
            {
                using var tpl = BakeOne(officialDir, key, s);
                if (tpl == null || tpl.Empty() || tpl.Width > search.Width || tpl.Height > search.Height) continue;
                using var res = new Mat();
                Cv2.MatchTemplate(search, tpl, res, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(res, out _, out double v, out _, out _);
                if (v > best) best = v;
            }
            return best;
        }

        private static int RunBake(string[] args)
        {
            if (args.Length < 4) { Console.WriteLine("[烘焙] bake 需要输出目录和订单栏比例"); return 1; }
            string outDir = args[2];
            double barScale = double.Parse(args[3]);
            double panelScale = args.Length > 4 && double.TryParse(args[4], out double ps) ? ps : barScale;
            string officialDir = args.Length > 5 ? args[5] : DefaultOfficialDir;

            string barDir = Path.Combine(outDir, "OrderBar");
            string panelDir = Path.Combine(outDir, "Panel");
            Directory.CreateDirectory(barDir);
            Directory.CreateDirectory(panelDir);

            foreach (var key in SourceOf.Keys)
            {
                using (var bar = BakeOne(officialDir, key, barScale))
                {
                    if (bar == null || bar.Empty()) { Console.WriteLine($"  [缺] {key} 订单栏"); continue; }
                    Cv2.ImWrite(Path.Combine(barDir, key + ".png"), bar);
                    Console.WriteLine($"  [订单栏] {key,-17} {bar.Width}x{bar.Height}  @{barScale:F2}");
                }
                using (var panel = BakeOne(officialDir, key, panelScale))
                {
                    if (panel == null || panel.Empty()) { Console.WriteLine($"  [缺] {key} 面板"); continue; }
                    Cv2.ImWrite(Path.Combine(panelDir, key + ".png"), panel);
                    Console.WriteLine($"  [面板]   {key,-17} {panel.Width}x{panel.Height} @{panelScale:F2}");
                }
            }
            Console.WriteLine($"[烘焙] 完成 → {outDir}");
            return 0;
        }

        // ═══════════════ 单张烘焙 ═══════════════

        /// <summary>官方 512 原图 → 裁 alpha 包围盒 → 等比缩放到 scale → 合成到底色（3 通道 BGR）。</summary>
        public static Mat? BakeOne(string officialDir, string key, double scale)
        {
            if (!SourceOf.TryGetValue(key, out var rel)) return null;
            string path = Path.Combine(officialDir, rel);
            if (!File.Exists(path)) return null;

            using var src = Cv2.ImRead(path, ImreadModes.Unchanged);
            if (src.Empty()) return null;
            using var bgra = EnsureBgra(src);

            var box = AlphaBox(bgra);
            if (box.Width < 4 || box.Height < 4) return null;

            using var crop = new Mat(bgra, box);
            int tw = Math.Max(4, (int)Math.Round(crop.Width * scale));
            int th = Math.Max(4, (int)Math.Round(crop.Height * scale));
            using var small = new Mat();
            Cv2.Resize(crop, small, new Size(tw, th), 0, 0, scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);

            // alpha 合成到底色，输出不透明 BGR（模板匹配只吃 3 通道灰度，透明边会变成 0 黑造成假边）
            var dst = new Mat(th, tw, MatType.CV_8UC3, BgColor);
            for (int y = 0; y < th; y++)
            {
                for (int x = 0; x < tw; x++)
                {
                    var p = small.At<Vec4b>(y, x);
                    double a = p.Item3 / 255.0;
                    byte b = (byte)Math.Round(p.Item0 * a + BgColor.Val0 * (1 - a));
                    byte g = (byte)Math.Round(p.Item1 * a + BgColor.Val1 * (1 - a));
                    byte r = (byte)Math.Round(p.Item2 * a + BgColor.Val2 * (1 - a));
                    dst.Set(y, x, new Vec3b(b, g, r));
                }
            }
            return dst;
        }

        private static Mat EnsureBgra(Mat src)
        {
            var dst = new Mat();
            if (src.Channels() == 4) src.CopyTo(dst);
            else if (src.Channels() == 3) Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2BGRA);
            else if (src.Channels() == 1) Cv2.CvtColor(src, dst, ColorConversionCodes.GRAY2BGRA);
            else src.ConvertTo(dst, MatType.CV_8UC4);
            return dst;
        }

        private static Rect AlphaBox(Mat bgra)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = 0; y < bgra.Height; y++)
            {
                for (int x = 0; x < bgra.Width; x++)
                {
                    if (bgra.At<Vec4b>(y, x).Item3 > 20)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            if (maxX < 0) return new Rect(0, 0, 0, 0);
            return new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        // ═══════════════ 帧处理（与诊断工具一致） ═══════════════

        private static Mat ToClientFrame(Mat raw)
        {
            Mat src = raw;
            int expectH = raw.Width * ClientH / ClientW;
            if (raw.Height > expectH + 10 && raw.Height <= expectH + 45)
                src = new Mat(raw, new Rect(0, raw.Height - expectH, raw.Width, expectH));

            var dst = new Mat();
            if (src.Width == ClientW && src.Height == ClientH) src.CopyTo(dst);
            else Cv2.Resize(src, dst, new Size(ClientW, ClientH));
            if (src != raw) src.Dispose();
            return dst;
        }

        private static Mat ToGray(Mat bgr)
        {
            var gray = new Mat();
            if (bgr.Channels() > 1) Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
            else bgr.CopyTo(gray);
            return gray;
        }

        private sealed class ConsoleLog : TrustSP.Services.Interfaces.ILogService
        {
            public event Action<string>? OnLogReceived { add { } remove { } }
            public bool IsEnabled { get; set; } = false;
            public bool VerboseEnabled { get; set; } = false;
            public bool TraceEnabled { get; set; } = false;
            public void Log(string message) { }
            public void LogDebug(string message) { }
            public void LogInfo(string message) { }
            public void LogWarning(string message) => Console.WriteLine("[WARN] " + message);
            public void LogError(string message) => Console.WriteLine("[ERR ] " + message);
            public void LogTrace(string message) { }
            public void LogCapture(string message) { }
            public int ClearLogFiles() => 0;
        }
    }
}