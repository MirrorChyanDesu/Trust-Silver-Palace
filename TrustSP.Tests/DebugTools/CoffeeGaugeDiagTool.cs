using System;
using System.Globalization;
using System.IO;
using OpenCvSharp;
using TrustSP.Helpers.Activity;
using TrustSP.Services.Interfaces;

namespace TrustSP.Tests.DebugTools
{
    /// <summary>
    /// 咖啡工坊「控火/打发 颜色判据」离线诊断——验证长按空格闭环的视觉判停是否成立。
    /// 吃一张控火截图（带标题栏或纯客户区都行），裁到 1920x1080 客户区，
    /// 读 roi.json 的 gauge：判停带 perfectZone 内统计 stopColor(f6ecc3) 命中占比，
    /// 并采样带内平均 BGR / 最亮像素，帮助校准 colorTolerance 与 hitRatio。
    /// 用法：ProgramTest --coffee-gauge &lt;截图路径&gt;
    /// 本工具只读不点、不改状态机；纯增量，不影响 --coffee-frame。
    /// </summary>
    public static class CoffeeGaugeDiagTool
    {
        private const int ClientW = 1920, ClientH = 1080;

        public static int Run(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            string imgPath = args.Length > 1 ? args[1] : "";
            if (string.IsNullOrWhiteSpace(imgPath) || !File.Exists(imgPath))
            {
                Console.WriteLine("[控火诊断] 用法: --coffee-gauge <截图路径>");
                return 1;
            }

            try
            {
                RoiCatalog.Load(new ConsoleLogSink());
                if (!RoiCatalog.IsLoaded) { Console.WriteLine("[控火诊断] ROI 加载失败"); return 2; }
                var g = RoiCatalog.Roi.Gauge;

                using var raw = Cv2.ImRead(imgPath, ImreadModes.Color);
                if (raw.Empty()) { Console.WriteLine("[控火诊断] 截图读取失败"); return 2; }
                Console.WriteLine($"[控火诊断] 原图 {raw.Width}x{raw.Height}");

                // 裁标题栏到客户区
                int top = raw.Height - ClientH;
                if (top < 0) top = 0;
                using var client = new Mat(raw, new Rect(0, top, Math.Min(ClientW, raw.Width), Math.Min(ClientH, raw.Height - top)));
                Console.WriteLine($"[控火诊断] 客户区 {client.Width}x{client.Height}（顶部裁 {top}px）");

                var stopBgr = ParseHexRgbToBgr(g.StopColor);
                int tol = g.ColorTolerance > 0 ? g.ColorTolerance : 28;
                double thr = g.HitRatio > 0 ? g.HitRatio : 0.25;
                Console.WriteLine($"[控火诊断] 目标色 RGB={g.StopColor} → BGR=({stopBgr[0]},{stopBgr[1]},{stopBgr[2]}) 容差={tol} 阈值={thr:F2}");

                DumpZone("槽全程", client, g.Rect, stopBgr, tol, thr);
                DumpZone("判停带", client, g.PerfectZone, stopBgr, tol, thr);
                DumpZone("精确火候文字", client, g.LabelRect, stopBgr, tol, thr);
                DumpZone("打发槽", client, g.FrothSlotRect, stopBgr, tol, thr);
                DumpAnchor(client, g.LabelRect);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[控火诊断] 异常: " + ex);
                return 3;
            }
        }

        private static void DumpZone(string name, Mat client, int[] a, Scalar stopBgr, int tol, double thr)
        {
            if (a == null || a.Length < 4) { Console.WriteLine($"  {name}: 无 ROI"); return; }
            int x1 = Math.Max(0, Math.Min(a[0], client.Width));
            int y1 = Math.Max(0, Math.Min(a[1], client.Height));
            int x2 = Math.Max(0, Math.Min(a[2], client.Width));
            int y2 = Math.Max(0, Math.Min(a[3], client.Height));
            int w = x2 - x1, h = y2 - y1;
            if (w <= 0 || h <= 0) { Console.WriteLine($"  {name}: ROI 无效 [{x1},{y1},{x2},{y2}]"); return; }

            using var roi = new Mat(client, new Rect(x1, y1, w, h));
            int rows = roi.Rows, cols = roi.Cols;
            int tb = (int)stopBgr[0], tg = (int)stopBgr[1], tr = (int)stopBgr[2];
            int hit = 0;
            long sb = 0, sg = 0, sr = 0;
            int maxB = 0, maxG = 0, maxR = 0, maxSum = -1;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    var p = roi.At<Vec3b>(y, x);
                    sb += p[0]; sg += p[1]; sr += p[2];
                    int sum = p[0] + p[1] + p[2];
                    if (sum > maxSum) { maxSum = sum; maxB = p[0]; maxG = p[1]; maxR = p[2]; }
                    if (Math.Abs(p[0] - tb) <= tol && Math.Abs(p[1] - tg) <= tol && Math.Abs(p[2] - tr) <= tol) hit++;
                }
            }
            int n = Math.Max(1, rows * cols);
            double ratio = (double)hit / n;
            string verdict = name == "判停带" ? (ratio >= thr ? "命中→应松手" : "未命中→继续升火") : "";
            Console.WriteLine($"  {name,-8} {w}x{h}@({x1},{y1})  米黄占比={ratio:F3}  " +
                              $"均色BGR=({sb / n},{sg / n},{sr / n})  最亮BGR=({maxB},{maxG},{maxR})  {verdict}");
        }

        /// <summary>huohou.bmp("精确火候")阶段锚点：在 labelRect 内做 TM_CCOEFF_NORMED，输出最大得分与命中判定（阈值0.7）。</summary>
        private static void DumpAnchor(Mat client, int[] labelRect)
        {
            const string key = "huohou";
            const double thr = 0.70;
            Console.WriteLine($"\n[控火诊断] ── 阶段锚点 {key}.bmp（阈值 {thr:F2}）──");
            var loader = new TemplateLoader(new ConsoleLogSink());
            loader.LoadAll();
            var tpls = loader.Get(key);
            if (tpls.Count == 0) { Console.WriteLine($"  {key} 模板未加载（键 {key}）→ 阶段识别不可用"); return; }
            if (labelRect == null || labelRect.Length < 4) { Console.WriteLine("  labelRect 无 ROI"); return; }
            int x1 = Math.Max(0, Math.Min(labelRect[0], client.Width));
            int y1 = Math.Max(0, Math.Min(labelRect[1], client.Height));
            int x2 = Math.Max(0, Math.Min(labelRect[2], client.Width));
            int y2 = Math.Max(0, Math.Min(labelRect[3], client.Height));
            if (x2 - x1 <= 4 || y2 - y1 <= 4) { Console.WriteLine($"  labelRect 无效 [{x1},{y1},{x2},{y2}]"); return; }

            using var gray = new Mat();
            if (client.Channels() > 1) Cv2.CvtColor(client, gray, ColorConversionCodes.BGR2GRAY);
            else client.CopyTo(gray);
            using var roi = new Mat(gray, new Rect(x1, y1, x2 - x1, y2 - y1));
            double best = 0;
            Point bestLoc = default;
            foreach (var tpl in tpls)
            {
                if (tpl.Width > roi.Width || tpl.Height > roi.Height)
                {
                    Console.WriteLine($"  模板 {tpl.Width}x{tpl.Height} > 锚点ROI {roi.Width}x{roi.Height} → 跳过");
                    continue;
                }
                using var res = new Mat();
                Cv2.MatchTemplate(roi, tpl, res, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(res, out _, out double maxVal, out Point loc, out _);
                Console.WriteLine($"  模板 {tpl.Width}x{tpl.Height} 最大得分={maxVal:F3} 位置=({x1 + loc.X},{y1 + loc.Y})");
                if (maxVal > best) { best = maxVal; bestLoc = new Point(x1 + loc.X, y1 + loc.Y); }
            }
            Console.WriteLine($"  → 最佳锚点得分={best:F3} {(best >= thr ? "命中→可开始长按空格" : "未命中→不按空格")} @({bestLoc.X},{bestLoc.Y})");
        }

        private static Scalar ParseHexRgbToBgr(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex.Length < 6) return new Scalar(195, 236, 246);
            try
            {
                int r = int.Parse(hex.Substring(0, 2), NumberStyles.HexNumber);
                int g = int.Parse(hex.Substring(2, 2), NumberStyles.HexNumber);
                int b = int.Parse(hex.Substring(4, 2), NumberStyles.HexNumber);
                return new Scalar(b, g, r);
            }
            catch { return new Scalar(195, 236, 246); }
        }

        /// <summary>最小 ILogService：诊断只打到控制台。</summary>
        private sealed class ConsoleLogSink : ILogService
        {
            public event Action<string>? OnLogReceived;
            public bool IsEnabled { get; set; } = true;
            public bool VerboseEnabled { get; set; } = true;
            public bool TraceEnabled { get; set; }
            private void Emit(string lvl, string m)
            {
                string line = $"[{lvl}] {m}";
                Console.WriteLine(line);
                OnLogReceived?.Invoke(line);
            }
            public void Log(string m) => Emit("INFO", m);
            public void LogDebug(string m) => Emit("DEBUG", m);
            public void LogInfo(string m) => Emit("INFO", m);
            public void LogWarning(string m) => Emit("WARN", m);
            public void LogError(string m) => Emit("ERROR", m);
            public void LogTrace(string m) => Emit("TRACE", m);
            public void LogCapture(string m) => Emit("CAPTURE", m);
            public int ClearLogFiles() => 0;
        }
    }
}
