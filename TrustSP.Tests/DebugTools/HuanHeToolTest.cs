using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using OpenCvSharp;
using TrustSP.Tests.Core;
using TrustSP.Tests.DebugTools;

namespace TrustSP.Tests.Tools.HuanHe;

public sealed class HuanHeToolTest : IDebugToolTest
{
    public string Name => "环合数值采集";
    public string Description => "Assets官方图标模板(原名) + 白环判满/进度 + 样本采集 / ROI 标定";

    public void Run(TestCaptureDrone drone)
    {
        Console.WriteLine("========================================");
        Console.WriteLine(" 环合数值采集 (图标 710,990,45,45 起步)");
        Console.WriteLine("========================================");
        Console.WriteLine(" [1] 实时预览与样本采集 (读取已保存 ROI)");
        Console.WriteLine(" [2] 重新标定 ROI (图标 / 数字区拖框)");
        Console.WriteLine(" [3] 数字模板标注 0-9 (无 OCR 时用)");
        Console.WriteLine("========================================");
        Console.Write("请输入编号: ");
        string? input = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(input)) input = "1";

        HuanHeRoiCalibratorTest.GrabFrame = () => drone.GetLatestFrame();

        switch (input.Trim())
        {
            case "2": HuanHeRoiCalibratorTest.Run(); return;
            case "3": LabelDigits(drone); return;
            default: LiveLoop(drone); break;
        }
    }

    internal static bool TryGetFrame(TestCaptureDrone drone, out Mat frame)
    {
        var f = drone.GetLatestFrame();
        if (f == null || f.Empty()) { frame = new Mat(); return false; }
        frame = f;
        return true;
    }

    private static void LiveLoop(TestCaptureDrone drone)
    {
        var cfg = HuanHeConfigTest.Load();
        using var detector = new HuanHeDetectorTest(cfg);

        bool autoSave = cfg.AutoSaveOnChange;
        int? lastAutoSaved = null;
        bool? lastFull = null;
        long lastSaveMs = int.MinValue;
        string lastElement = "?";
        const string win = "HuanHe S=采样 E/F=基线 X=清 A=自动 D=数字 R=重载 T=图鉴 C=重置 ESC=退出";

        Console.WriteLine($"模板元素({detector.IconTemplateCount}): {string.Join(", ", detector.IconTemplateDisplayNames)}");
        Console.WriteLine($"图标模板: {detector.IconTemplateCount} 张(掩模{(cfg.UseTemplateMask ? "开" : "关")}) | 数字模板: {detector.TemplateDigitCount} 个");
        Console.WriteLine($"判满: 白环阈值{cfg.RingFullThreshold:F2} 防抖{cfg.RingConfirmFrames}帧 满值参考{cfg.RingFullReferenceRatio:F3} | 数字识别: {(cfg.UseDigitOcr ? "开" : "关(D键开)")} | 颜色基线 {cfg.CircleEmptyColors.Count} 套(辅助)");

        var sw = Stopwatch.StartNew();
        long lastPrint = 0;

        while (true)
        {
            if (!TryGetFrame(drone, out var frame)) { Thread.Sleep(10); continue; }
            using (frame)
            {
                var r = detector.Analyze(frame);
                using (r)
                {
                    if (r.Element != "?") lastElement = r.Element;

                    bool? curFull = cfg.UseRingDetection ? r.RingFull
                                  : cfg.UseCircleFullDetection ? r.CircleFull : null;

                    // 画面剧变(加载/切角色)中的翻转不落盘
                    bool stable = !cfg.AutoSaveRequireStable
                                  || detector.HistBriMax - detector.HistBriMin <= cfg.AutoSaveMaxBriRange;

                    if (autoSave && stable && r.ConfirmedValue is { } cv && cv != lastAutoSaved)
                    {
                        SaveSample(cfg, r, cv.ToString(), lastElement, auto: true);
                        lastAutoSaved = cv;
                    }
                    if (autoSave && stable && curFull is { } cf && cf != lastFull && lastFull != null
                        && sw.ElapsedMilliseconds - lastSaveMs >= cfg.AutoSaveCooldownMs)
                    {
                        SaveSample(cfg, r, cf ? "FULL" : "EMPTY", r.CircleElement != "?" ? r.CircleElement : lastElement, auto: true);
                        lastSaveMs = sw.ElapsedMilliseconds;
                    }
                    if (curFull is { } cf2) lastFull = cf2;

                    using var show = frame.Clone();
                    Cv2.Rectangle(show, r.IconRoiUsed, r.IconFound ? Scalar.Green : new Scalar(0, 69, 255), 2);
                    if (cfg.UseDigitOcr)
                        Cv2.Rectangle(show, r.DigitRoi, new Scalar(0, 215, 255), 1);

                    string info = cfg.UseDigitOcr
                        ? $"raw={r.OcrRaw}({r.OcrScore:F2}) val={r.RawValue?.ToString() ?? "-"} " +
                          $"conf={r.ConfirmedValue?.ToString() ?? "-"}({r.ConfirmHits}/{cfg.ConfirmFrames}) " +
                          $"icon={r.IconScore:F2} elem={lastElement}"
                        : $"icon={r.IconScore:F2} elem={lastElement}";
                    if (cfg.UseRingDetection)
                    {
                        info += $" ring={r.RingWhiteRatio:F2}({r.RingPercent:P0})";
                        info += r.RingFull is { } rf ? (rf ? " [FULL]" : " [----]") : "";
                    }
                    else if (cfg.UseCircleFullDetection)
                    {
                        info += $" bri={r.CircleBrightness:F0}";
                        info += r.CircleFull is { } cfv ? $" {r.CircleElement} e={r.CircleEmptyDist:F0} f={r.CircleFullDist:F0} {(cfv ? "[FULL]" : "[----]")}" : " [E/F采基线]";
                    }
                    Cv2.PutText(show, info, new OpenCvSharp.Point(12, 28), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 0), 3, LineTypes.AntiAlias);
                    Cv2.PutText(show, info, new OpenCvSharp.Point(12, 28), HersheyFonts.HersheySimplex, 0.7, new Scalar(180, 255, 180), 1, LineTypes.AntiAlias);

                    using var preview = new Mat();
                    Cv2.Resize(show, preview, new OpenCvSharp.Size(1280, 720));
                    Cv2.ImShow("Game Preview", preview);
                    Cv2.ImShow(win, show);
                    using var iconZoom = Zoom(r.IconCrop, 6);
                    Cv2.ImShow("icon x6", iconZoom);

                    if (sw.ElapsedMilliseconds - lastPrint > 500)
                    {
                        lastPrint = sw.ElapsedMilliseconds;
                        Console.Write($"\r{info} | bri[{detector.HistBriMin:F0}~{detector.HistBriMax:F0}] ");
                    }

                    int k = Cv2.WaitKey(10);
                    if (k == 27) break;

                    if (k is 's' or 'S')
                    {
                        Console.WriteLine();
                        Console.Write($"真实值(回车={r.ConfirmedValue ?? r.RawValue}): ");
                        string tv = Console.ReadLine()?.Trim();
                        if (string.IsNullOrEmpty(tv)) tv = (r.ConfirmedValue ?? r.RawValue)?.ToString() ?? "";
                        Console.Write($"元素种类(回车={lastElement}): ");
                        string el = Console.ReadLine()?.Trim();
                        if (string.IsNullOrEmpty(el)) el = lastElement;
                        SaveSample(cfg, r, tv, el, auto: false);
                    }
                    else if (k is 'e' or 'E' or 'f' or 'F')
                    {
                        bool empty = k is 'e' or 'E';
                        Console.WriteLine($"\n圈内色 {HuanHeConfigTest.ToHex(r.IconColor)} ring={r.RingWhiteRatio:F2}");
                        string def = r.Element != "?" ? r.Element
                            : detector.NearestBaselineElement(new Vec3f(r.IconColor.Item0, r.IconColor.Item1, r.IconColor.Item2), 120) ?? "";
                        Console.Write($"{(empty ? "未满" : "已满")}基线 → 元素名(回车={(def == "" ? "必填" : def)}): ");
                        var el = Console.ReadLine()?.Trim();
                        if (string.IsNullOrEmpty(el)) el = def;
                        if (string.IsNullOrEmpty(el)) Console.WriteLine("未填元素名,已取消");
                        else
                        {
                            string hex = HuanHeConfigTest.ToHex(r.IconColor);
                            if (empty) cfg.CircleEmptyColors[el] = hex; else cfg.CircleFullColors[el] = hex;
                            detector.ReloadBaselines(); cfg.Save();
                            Console.WriteLine($"[{el}] {(empty ? "未满" : "已满")}基线 = {hex}");
                        }
                    }
                    else if (k is 'x' or 'X')
                    {
                        cfg.CircleEmptyColors.Clear(); cfg.CircleFullColors.Clear();
                        detector.ReloadBaselines(); cfg.Save();
                        Console.WriteLine("\n全部颜色基线已清除(白环判满不受影响)");
                    }
                    else if (k is 'a' or 'A') { autoSave = !autoSave; Console.WriteLine($"\n自动保存: {autoSave}"); }
                    else if (k is 'd' or 'D')
                    {
                        cfg.UseDigitOcr = !cfg.UseDigitOcr; cfg.Save();
                        Console.WriteLine($"\n数字识别(黄框): {(cfg.UseDigitOcr ? "开" : "关")}");
                    }
                    else if (k is 'r' or 'R')
                    {
                        detector.ReloadTemplates();
                        lastElement = "?";
                        Console.WriteLine($"\n模板已重载: {detector.IconTemplateCount} 张 [{string.Join(", ", detector.IconTemplateNames)}]");
                    }
                    else if (k is 't' or 'T') { detector.ShowGallery(); }
                    else if (k is 'c' or 'C') { detector.ResetConfirm(); lastAutoSaved = null; }
                }
            }
        }
        Cv2.DestroyAllWindows();
    }

    private static void LabelDigits(TestCaptureDrone drone)
    {
        var cfg = HuanHeConfigTest.Load();
        cfg.UseDigitOcr = true;   // 标注数字必须开数字处理,否则截到空图
        Directory.CreateDirectory(cfg.DigitTemplateDir);
        using var detector = new HuanHeDetectorTest(cfg);

        Console.WriteLine("实时窗口中按 空格=截取数字区逐字符标注(0-9回车保存,s跳过,q结束),ESC=退出。");
        while (true)
        {
            if (!TryGetFrame(drone, out var frame)) { Thread.Sleep(10); continue; }
            using (frame)
            {
                var r = detector.Analyze(frame);
                using (r)
                {
                    Cv2.ImShow("数字标注(SPACE=截取, ESC=退出)", r.DigitBin);
                    int k = Cv2.WaitKey(10);
                    if (k == 27) break;
                    if (k == ' ') CaptureAndLabel(cfg, r);
                }
            }
        }
        Cv2.DestroyAllWindows();
    }

    private static void CaptureAndLabel(HuanHeConfigTest cfg, HuanHeFrameResultTest r)
    {
        var chars = HuanHeDetectorTest.Segment(r.DigitBin);
        if (chars.Count == 0) { Console.WriteLine("未分割出字符"); return; }
        Console.WriteLine($"分割出 {chars.Count} 个字符:");
        for (int i = 0; i < chars.Count; i++)
        {
            using var big = Zoom(chars[i], 8);
            Cv2.ImShow($"char{i}", big);
            Console.Write($"  char{i} → 输入 0-9(s 跳过 / q 结束): ");
            var line = Console.ReadLine()?.Trim();
            Cv2.DestroyWindow($"char{i}");
            if (line == "q") break;
            if (string.IsNullOrEmpty(line) || line == "s" || line.Length != 1 || !char.IsDigit(line[0])) continue;
            int n = 0;
            string path;
            do { path = Path.Combine(cfg.DigitTemplateDir, $"{line[0]}_{n++}.png"); } while (File.Exists(path));
            chars[i].SaveImage(path);
            Console.WriteLine($"  已保存 {path}");
        }
        foreach (var m in chars) m.Dispose();
        Cv2.DestroyAllWindows();
    }

    private static void SaveSample(HuanHeConfigTest cfg, HuanHeFrameResultTest r, string trueValue, string element, bool auto)
    {
        Directory.CreateDirectory(cfg.SampleDir);
        string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        string baseName = Path.Combine(cfg.SampleDir, $"{ts}_v{(string.IsNullOrEmpty(trueValue) ? "?" : trueValue)}");

        if (!r.IconCrop.Empty()) r.IconCrop.SaveImage(baseName + "_icon.png");
        if (!r.DigitCrop.Empty()) r.DigitCrop.SaveImage(baseName + "_digit.png");
        if (!r.DigitBin.Empty()) r.DigitBin.SaveImage(baseName + "_bin.png");

        var meta = new
        {
            time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            trueValue,
            element,
            auto,
            ocr = r.OcrRaw,
            ocrScore = r.OcrScore,
            value = r.RawValue,
            confirmed = r.ConfirmedValue,
            iconScore = r.IconScore,
            iconRoi = new { r.IconRoiUsed.X, r.IconRoiUsed.Y, r.IconRoiUsed.Width, r.IconRoiUsed.Height },
            iconColorBgr = new { b = r.IconColor.Item0, g = r.IconColor.Item1, r = r.IconColor.Item2 },
            ring = new { ratio = r.RingWhiteRatio, percent = r.RingPercent, full = r.RingFull },
            circle = new
            {
                element = r.CircleElement,
                brightness = r.CircleBrightness,
                delta = r.CircleDelta,
                emptyDist = r.CircleEmptyDist,
                fullDist = r.CircleFullDist,
                full = r.CircleFull
            },
        };
        File.AppendAllText(Path.Combine(cfg.SampleDir, "samples.jsonl"),
            JsonSerializer.Serialize(meta) + Environment.NewLine);
        Console.WriteLine($"样本已保存: {baseName}_*.png");
    }

    private static Mat Zoom(Mat m, double f)
    {
        if (m.Empty()) return new Mat(270, 270, MatType.CV_8UC3, new Scalar(30, 30, 30));
        var r = new Mat();
        Cv2.Resize(m, r, new OpenCvSharp.Size(Math.Max(1, (int)(m.Width * f)), Math.Max(1, (int)(m.Height * f))), 0, 0, InterpolationFlags.Nearest);
        return r;
    }
}