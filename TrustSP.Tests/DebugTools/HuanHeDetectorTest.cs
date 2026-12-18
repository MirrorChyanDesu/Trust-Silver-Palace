using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TrustSP.Tests.DebugTools;

/// <summary>单帧分析结果。内含裁剪图,用完调用 Dispose()。</summary>
public sealed class HuanHeFrameResultTest : IDisposable
{
    public bool IconFound;
    public double IconScore;
    public string Element = "?";
    public Rect IconRoiUsed;
    public Rect DigitRoi;
    public string OcrRaw = "";
    public float OcrScore;
    public int? RawValue;
    public int? ConfirmedValue;
    public int ConfirmHits;
    public Vec3b IconColor;
    public Mat IconCrop = new();
    public Mat DigitCrop = new();
    public Mat DigitBin = new();

    // —— 圈内颜色判满(辅助) ——
    public string CircleElement = "?";
    public double CircleBrightness;
    public double CircleDelta;
    public bool CircleFlash;
    public double CircleEmptyDist = -1;
    public double CircleFullDist = -1;
    public bool? CircleFull;

    // ——   白环判满 ——
    public double RingWhiteRatio;
    public double RingPercent;      // 估算进度 0~1
    public bool? RingFull;          // 防抖后的判定

    public void Dispose() { IconCrop.Dispose(); DigitCrop.Dispose(); DigitBin.Dispose(); }
}

public sealed class HuanHeDetectorTest : IDisposable
{
    private readonly HuanHeConfigTest _cfg;
    private readonly List<(string Name, Mat Tpl, Mat Mask)> _iconTpls = new();
    private readonly Dictionary<char, List<Mat>> _digitTpls = new();

    public Func<Mat, Mat, (string Text, float Score)>? OcrEngine;

    private readonly List<int> _recent = new();
    private int _lastRaw = -1;
    private int? _sticky;
    private int _miss;

    private Vec3f _lastCircle;
    private bool _hasLast;
    private readonly Dictionary<string, Vec3f> _emptyBases = new();
    private readonly Dictionary<string, Vec3f> _fullBases = new();
    private readonly Queue<Vec3f> _colorHist = new();
    private readonly Queue<double> _brightHist = new();

    private readonly Queue<bool> _ringHist = new();
    private bool? _ringSticky;

    public HuanHeDetectorTest(HuanHeConfigTest cfg)
    {
        _cfg = cfg;
        ReloadTemplates();
        ReloadBaselines();
    }

    public int TemplateDigitCount => _digitTpls.Values.Sum(l => l.Count);
    public int IconTemplateCount => _iconTpls.Count;
    public IEnumerable<string> IconTemplateNames => _iconTpls.Select(t => t.Name);
    public double HistBriMin => _brightHist.Count > 0 ? _brightHist.Min() : -1;
    public double HistBriMax => _brightHist.Count > 0 ? _brightHist.Max() : -1;

    private static readonly string[] ImgExts = { ".png", ".bmp", ".jpg", ".jpeg", ".webp" };

    // ——   rect编号→元素名:JSON矩形块没名字,代码兜底叫rect0~5,这里翻译成人话
    //    默认按"从左到右=光灵咒暗魂相"推测,按T弹图鉴核对,不符就调换两行位置
    private static readonly Dictionary<string, string> ElemNameMap = new()
    {
        ["rect0"] = "光",
        ["rect1"] = "灵",
        ["rect2"] = "咒",
        ["rect3"] = "暗",
        ["rect4"] = "魂",
        ["rect5"] = "相",
    };
    public static string DisplayName(string tplName) =>
        ElemNameMap.TryGetValue(tplName, out var n) ? n : tplName;
    public IEnumerable<string> IconTemplateDisplayNames => _iconTpls.Select(t => DisplayName(t.Name));

    /// <summary>中文/特殊字符路径安全读取(ImRead 不一定支持,统一走 ImDecode)</summary>
    private static Mat ImReadSafe(string path, ImreadModes mode = ImreadModes.Color)
    {
        try { return Cv2.ImDecode(File.ReadAllBytes(path), mode); }
        catch { return new Mat(); }
    }

    public void ReloadBaselines()
    {
        _emptyBases.Clear(); _fullBases.Clear();
        foreach (var (el, hex) in _cfg.CircleEmptyColors)
            if (HuanHeConfigTest.TryParseHexBgr(hex, out var eb))
                _emptyBases[el] = new Vec3f(eb.Item0, eb.Item1, eb.Item2);
        foreach (var (el, hex) in _cfg.CircleFullColors)
            if (HuanHeConfigTest.TryParseHexBgr(hex, out var fb))
                _fullBases[el] = new Vec3f(fb.Item0, fb.Item1, fb.Item2);
    }

    public string? NearestBaselineElement(Vec3f color, double maxDist)
    {
        string? best = null; double bd = maxDist;
        foreach (var (el, eb) in _emptyBases)
        { double d = Dist(color, eb); if (d < bd) { bd = d; best = el; } }
        foreach (var (el, fb) in _fullBases)
        { double d = Dist(color, fb); if (d < bd) { bd = d; best = el; } }
        return best;
    }

    /// <summary>模板图鉴(T键):弹出全部模板,窗口标题=模板名→显示名,核对rectN对应哪个元素</summary>
    public void ShowGallery()
    {
        if (_iconTpls.Count == 0) { Console.WriteLine("没有已加载的模板"); return; }
        foreach (var (name, tpl, _) in _iconTpls)
        {
            double f = tpl.Width < 100 ? 4 : 1;
            using var big = new Mat();
            Cv2.Resize(tpl, big, new OpenCvSharp.Size(Math.Max(1, (int)(tpl.Width * f)), Math.Max(1, (int)(tpl.Height * f))), 0, 0, InterpolationFlags.Nearest);
            Cv2.ImShow($"{name} = {DisplayName(name)}", big);
        }
        Console.WriteLine("图鉴:窗口标题=模板名→显示名。对照颜色核对,顺序不对改ElemNameMap后按R重载。按任意键关闭…");
        Cv2.WaitKey(0);
        Cv2.DestroyAllWindows();
    }

    // ============ 模板加载:Assets 官方图(原名) → atlas json 裁片 → TestAssets 手工覆盖 ============
    public void ReloadTemplates()
    {
        foreach (var (_, t, m) in _iconTpls) { t.Dispose(); m.Dispose(); }
        _iconTpls.Clear();
        foreach (var l in _digitTpls.Values) foreach (var t in l) t.Dispose();
        _digitTpls.Clear();

        // 同名后者覆盖前者
        var loaded = new Dictionary<string, Mat>();
        void AddMat(string name, Mat src)
        {
            if (src.Empty()) return;
            var m = src;
            if (_cfg.ResizeTemplateToRoi && (m.Width != _cfg.IconW || m.Height != _cfg.IconH))
            {
                var rs = new Mat();
                Cv2.Resize(m, rs, new Size(_cfg.IconW, _cfg.IconH), 0, 0, InterpolationFlags.Area);
                m.Dispose();
                m = rs;
            }
            if (loaded.TryGetValue(name, out var old)) old.Dispose();
            loaded[name] = m;
        }

        // ① 主项目 Assets 官方图标(递归,文件名=元素名,不改名)
        if (Directory.Exists(_cfg.GameIconDir))
            foreach (var f in Directory.EnumerateFiles(_cfg.GameIconDir, "*", SearchOption.AllDirectories)
                         .Where(f => ImgExts.Contains(Path.GetExtension(f).ToLowerInvariant())))
                AddMat(Path.GetFileNameWithoutExtension(f), ImReadSafe(f));

        // ② 图集 json 容错解析:递归找含 x/y/w/h 的对象,从同目录最大图里裁
        if (Directory.Exists(_cfg.GameIconDir))
            foreach (var jf in Directory.EnumerateFiles(_cfg.GameIconDir, "*.json", SearchOption.AllDirectories).Take(5))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jf));
                    var rects = new List<(string Name, Rect R)>();
                    CollectRects(doc.RootElement, null, rects, 0);
                    if (rects.Count == 0) continue;

                    var dir = Path.GetDirectoryName(jf)!;
                    var atlas = Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
                        .Where(f => ImgExts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        .Select(f => (File: f, Len: new FileInfo(f).Length))
                        .OrderByDescending(t => t.Len).FirstOrDefault().File;
                    if (atlas == null) continue;
                    using var atlasMat = ImReadSafe(atlas);
                    if (atlasMat.Empty()) continue;

                    foreach (var (name, r) in rects)
                    {
                        var rr = r; rr.X = Math.Max(0, rr.X); rr.Y = Math.Max(0, rr.Y);
                        rr.Width = Math.Min(rr.Width, atlasMat.Width - rr.X);
                        rr.Height = Math.Min(rr.Height, atlasMat.Height - rr.Y);
                        if (rr.Width < 8 || rr.Height < 8) continue;
                        AddMat(name, atlasMat.SubMat(rr).Clone());
                    }
                }
                catch { /* json 结构不认识就跳过 */ }
            }

        // ③ TestAssets 手工模板(同名覆盖,手工裁的优先)
        if (Directory.Exists(_cfg.IconTemplateDir))
            foreach (var f in Directory.EnumerateFiles(_cfg.IconTemplateDir)
                         .Where(f => ImgExts.Contains(Path.GetExtension(f).ToLowerInvariant())))
                AddMat(Path.GetFileNameWithoutExtension(f), ImReadSafe(f));

        // 统一加圆形掩模
        foreach (var (name, m) in loaded)
        {
            var mask = new Mat(m.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.Circle(mask, m.Width / 2, m.Height / 2, Math.Min(m.Width, m.Height) / 2, Scalar.All(255), -1);
            _iconTpls.Add((name, m, mask));
        }
    }

    /// <summary>递归收集 json 里所有带 x/y/w/h 的矩形(兼容 width/height 写法、嵌套对象、对象数组)</summary>
    private static void CollectRects(JsonElement e, string? name, List<(string, Rect)> acc, int depth)
    {
        if (acc.Count >= 64 || depth > 6) return;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                string? cur = name;
                int? x = null, y = null, w = null, h = null;
                foreach (var p in e.EnumerateObject())
                {
                    var k = p.Name.Trim().ToLowerInvariant();
                    if (p.Value.ValueKind == JsonValueKind.Number)
                    {
                        switch (k)
                        {
                            case "x": x = p.Value.GetInt32(); break;
                            case "y": y = p.Value.GetInt32(); break;
                            case "w" or "width": w = p.Value.GetInt32(); break;
                            case "h" or "height": h = p.Value.GetInt32(); break;
                        }
                    }
                    else if (p.Value.ValueKind == JsonValueKind.String && k is "name" or "key" or "id" or "title")
                        cur = p.Value.GetString();
                }
                if (x.HasValue && y.HasValue && w.HasValue && h.HasValue && w > 0 && h > 0)
                    acc.Add((string.IsNullOrEmpty(cur) ? $"rect{acc.Count}" : cur, new Rect(x.Value, y.Value, w.Value, h.Value)));
                foreach (var p in e.EnumerateObject())
                    CollectRects(p.Value, cur, acc, depth + 1);
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    CollectRects(item, name, acc, depth + 1);
                break;
        }
    }

    public HuanHeFrameResultTest Analyze(Mat frame)
    {
        var r = new HuanHeFrameResultTest();
        if (frame.Empty()) return r;

        // ① 图标定位(模板+圆形掩模,无模板走颜色兜底)
        Rect iconRect = _cfg.IconRoi;
        if (_iconTpls.Count > 0)
        {
            var search = Expand(_cfg.IconRoi, _cfg.SearchRadius, frame.Width, frame.Height);
            if (search.Width > 0 && search.Height > 0)
            {
                using var searchRoi = frame.SubMat(search);
                double best = -1; Point bestLoc = default; string bestEl = "?";
                int bw = 0, bh = 0;
                foreach (var (el, tpl, mask) in _iconTpls)
                {
                    if (tpl.Width > searchRoi.Width || tpl.Height > searchRoi.Height) continue;
                    using var res = new Mat();
                    if (_cfg.UseTemplateMask)
                    {
                        Cv2.MatchTemplate(searchRoi, tpl, res, TemplateMatchModes.CCoeffNormed, mask);
                        Cv2.PatchNaNs(res, -1f);   // 掩模匹配偶发NaN,压掉
                    }
                    else
                        Cv2.MatchTemplate(searchRoi, tpl, res, TemplateMatchModes.CCoeffNormed);
                    Cv2.MinMaxLoc(res, out _, out var max, out _, out var maxLoc);
                    if (max > best) { best = max; bestLoc = maxLoc; bestEl = el; bw = tpl.Width; bh = tpl.Height; }
                }
                // 分数照记(诊断用),元素名只在过阈值时输出(不报低分垃圾)
                if (best >= 0) r.IconScore = Math.Max(0, best);
                if (best >= _cfg.IconScoreThreshold)
                {
                    // ROI 尺寸归一到配置值,环几何不随模板尺寸漂
                    int mcx = search.X + bestLoc.X + bw / 2;
                    int mcy = search.Y + bestLoc.Y + bh / 2;
                    iconRect = new Rect(mcx - _cfg.IconW / 2, mcy - _cfg.IconH / 2, _cfg.IconW, _cfg.IconH);
                    r.Element = DisplayName(bestEl);
                }
            }
        }
        r.IconRoiUsed = ClampRect(iconRect, frame);

        // 圈心颜色采样
        using (var iconSub = frame.SubMat(r.IconRoiUsed))
        {
            int cw = Math.Max(1, (int)(iconSub.Width * _cfg.CircleInnerRatio));
            int ch = Math.Max(1, (int)(iconSub.Height * _cfg.CircleInnerRatio));
            using var center = iconSub.SubMat(new Rect((iconSub.Width - cw) / 2, (iconSub.Height - ch) / 2, cw, ch));
            var mean = Cv2.Mean(center);
            r.IconColor = new Vec3b((byte)mean[0], (byte)mean[1], (byte)mean[2]);
        }

        // 元素颜色兜底:模板分没过阈值时,用图内色和你采的6元素基线比距离,取最近者
        if (string.IsNullOrEmpty(r.Element) || r.Element.Length != 2 || "光灵咒暗魂相".IndexOf(r.Element) < 0)

        {
            var near = NearestBaselineElement(
                new Vec3f(r.IconColor.Item0, r.IconColor.Item1, r.IconColor.Item2),
                Math.Max(1, _cfg.CircleElementMatchDist));
            if (near != null)
            {
                // 暗/魂裁决(与通道顺序无关):紫色=品红系,G通道是三通道最小;蓝色=魂,G居中。
                // BGR/RGB 两种排布下 Item1 恒为 G,所以只看 G 是否最小,不怕通道顺序。
                near = (r.IconColor.Item1 < r.IconColor.Item0 && r.IconColor.Item1 < r.IconColor.Item2)
                     ? "暗" : "魂";
                r.Element = near;
            }

        }

        if (_iconTpls.Count > 0) r.IconFound = r.IconScore >= _cfg.IconScoreThreshold;
        else
        {
            var hex = _cfg.IconColorHex.TrimStart('#');
            byte cr = Convert.ToByte(hex[..2], 16), cg = Convert.ToByte(hex.Substring(2, 2), 16), cb = Convert.ToByte(hex[4..], 16);
            double dist = Math.Sqrt(Math.Pow(r.IconColor.Item2 - cr, 2) + Math.Pow(r.IconColor.Item1 - cg, 2) + Math.Pow(r.IconColor.Item0 - cb, 2));
            r.IconScore = Math.Max(0, 1.0 - dist / 441.67);
            r.IconFound = r.IconScore >= _cfg.ColorScoreThreshold;
        }

        // 图标裁剪永远要(预览窗口用)
        r.IconCrop = frame.SubMat(r.IconRoiUsed).Clone();

        // ②③④ 数字识别(默认关:D 键可开;白环判满不依赖它)
        if (_cfg.UseDigitOcr)
        {
            r.DigitRoi = ClampRect(_cfg.ManualDigit ? _cfg.DigitRoi : DeriveDigitRoi(r.IconRoiUsed, _cfg), frame);
            using (var digitSub = frame.SubMat(r.DigitRoi))
            {
                r.DigitCrop = digitSub.Clone();
                using var gray = new Mat();
                Cv2.CvtColor(digitSub, gray, ColorConversionCodes.BGR2GRAY);
                Cv2.Resize(gray, gray, new Size((int)(gray.Width * _cfg.DigitZoom), (int)(gray.Height * _cfg.DigitZoom)), 0, 0, InterpolationFlags.Cubic);
                var bin = new Mat();
                if (_cfg.BinThreshold > 0) Cv2.Threshold(gray, bin, _cfg.BinThreshold, 255, ThresholdTypes.Binary);
                else Cv2.Threshold(gray, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
                if (Cv2.CountNonZero(bin) > (long)bin.Width * bin.Height / 2) Cv2.BitwiseNot(bin, bin);
                r.DigitBin = bin;
            }

            if (OcrEngine != null)
            {
                var (txt, sc) = OcrEngine(r.DigitBin, r.DigitCrop);
                r.OcrRaw = new string(txt.Where(char.IsDigit).ToArray());
                r.OcrScore = sc;
            }
            else if (TemplateDigitCount > 0)
            {
                var (raw, sc) = MatchDigits(r.DigitBin);
                r.OcrRaw = raw; r.OcrScore = sc;
            }
            r.RawValue = r.OcrRaw.Length > 0 && int.TryParse(r.OcrRaw, out var pv) ? pv : null;

            if (r.RawValue is { } val)
            {
                if (val != _lastRaw) { _recent.Clear(); _lastRaw = val; }
                _recent.Add(val);
                if (_recent.Count > _cfg.ConfirmFrames) _recent.RemoveAt(0);
                _miss = 0;
                if (_recent.Count >= _cfg.ConfirmFrames && _recent.Distinct().Count() == 1) _sticky = val;
            }
            else
            {
                _recent.Clear(); _lastRaw = -1;
                if (++_miss >= _cfg.ConfirmFrames * 2) _sticky = null;
            }
            r.ConfirmHits = _recent.Count;
            r.ConfirmedValue = _sticky;
        }

        RecordCircle(r);
        MeasureRing(r, frame);
        return r;
    }

    public void ResetConfirm() { _recent.Clear(); _lastRaw = -1; _sticky = null; _miss = 0; _ringHist.Clear(); _ringSticky = null; }

    private void RecordCircle(HuanHeFrameResultTest r)
    {
        var c = r.IconColor;
        var f = new Vec3f(c.Item0, c.Item1, c.Item2);
        r.CircleBrightness = (c.Item0 + c.Item1 + c.Item2) / 3.0;

        if (_hasLast)
        {
            r.CircleDelta = Dist(f, _lastCircle);
            r.CircleFlash = r.CircleDelta >= _cfg.CircleFlashThreshold;
        }

        _colorHist.Enqueue(f);
        _brightHist.Enqueue(r.CircleBrightness);
        int max = Math.Max(1, _cfg.CircleHistorySize);
        while (_colorHist.Count > max) { _colorHist.Dequeue(); _brightHist.Dequeue(); }

        r.CircleElement = "?"; r.CircleEmptyDist = -1; r.CircleFullDist = -1; r.CircleFull = null;
        if (_emptyBases.Count > 0 && _fullBases.Count > 0)
        {
            string? el = null;
            if (r.Element != "?" && _emptyBases.ContainsKey(r.Element) && _fullBases.ContainsKey(r.Element))
                el = r.Element;
            else
            {
                double bd = Math.Max(1, _cfg.CircleElementMatchDist);
                foreach (var (e2, eb) in _emptyBases)
                {
                    if (!_fullBases.TryGetValue(e2, out var fb)) continue;
                    double d = Math.Min(Dist(f, eb), Dist(f, fb));
                    if (d < bd) { bd = d; el = e2; }
                }
            }
            if (el != null)
            {
                r.CircleElement = el;
                r.CircleEmptyDist = Dist(f, _emptyBases[el]);
                r.CircleFullDist = Dist(f, _fullBases[el]);
                bool nearer = r.CircleFullDist < r.CircleEmptyDist * Math.Max(0.01, _cfg.CircleBaselineMargin);
                bool inCap = _cfg.CircleMaxFullDist <= 0 || r.CircleFullDist <= _cfg.CircleMaxFullDist;
                r.CircleFull = nearer && inCap;
            }
        }
        _lastCircle = f;
        _hasLast = true;
    }

    // ============   白色进度环判满 + 防抖 + 进度估算 ============
    private void MeasureRing(HuanHeFrameResultTest r, Mat frame)
    {
        r.RingWhiteRatio = 0; r.RingPercent = 0;
        if (!_cfg.UseRingDetection) { r.RingFull = null; return; }

        var icon = r.IconRoiUsed;
        double cx = icon.X + icon.Width / 2.0, cy = icon.Y + icon.Height / 2.0;
        int rOut = Math.Max(3, (int)(icon.Width * _cfg.RingOuterRatio / 2));
        int rIn = Math.Max(1, (int)(icon.Width * _cfg.RingInnerRatio / 2));
        if (rOut > rIn + 1)
        {
            var box = ClampRect(new Rect((int)cx - rOut, (int)cy - rOut, rOut * 2, rOut * 2), frame);
            if (box.Width >= 4 && box.Height >= 4)
            {
                using var sub = frame.SubMat(box);
                using var white = new Mat();
                Cv2.InRange(sub,
                    new Scalar(_cfg.RingWhiteMin, _cfg.RingWhiteMin, _cfg.RingWhiteMin),
                    new Scalar(255, 255, 255), white);
                using var annulus = new Mat(sub.Size(), MatType.CV_8UC1, Scalar.All(0));
                var center = new Point((int)(cx - box.X), (int)(cy - box.Y));
                Cv2.Circle(annulus, center, rOut, Scalar.All(255), -1);
                Cv2.Circle(annulus, center, rIn, Scalar.All(0), -1);
                int total = Cv2.CountNonZero(annulus);
                if (total > 0)
                {
                    Cv2.BitwiseAnd(white, annulus, white);
                    r.RingWhiteRatio = Cv2.CountNonZero(white) / (double)total;
                }
            }
        }

        if (_cfg.RingFullReferenceRatio > 0.01)
            r.RingPercent = Math.Clamp(r.RingWhiteRatio / _cfg.RingFullReferenceRatio, 0, 1);

        // 防抖:连续 N 帧一致才翻转(特效闪帧不触发)
        bool raw = r.RingWhiteRatio >= _cfg.RingFullThreshold;
        _ringHist.Enqueue(raw);
        int need = Math.Max(1, _cfg.RingConfirmFrames);
        while (_ringHist.Count > need) _ringHist.Dequeue();
        if (_ringHist.Count >= need && _ringHist.Distinct().Count() == 1)
            _ringSticky = raw;
        r.RingFull = _ringSticky;
    }

    private static double Dist(Vec3f a, Vec3f b)
    {
        double db = a.Item0 - b.Item0, dg = a.Item1 - b.Item1, dr = a.Item2 - b.Item2;
        return Math.Sqrt(db * db + dg * dg + dr * dr);
    }

    public static Rect DeriveDigitRoi(Rect icon, HuanHeConfigTest cfg)
    {
        int h = Math.Min(cfg.DigitH, icon.Height);
        int y = icon.Y + (icon.Height - h) / 2;
        return new Rect(icon.X + icon.Width + cfg.DigitGap, y, cfg.DigitW, h);
    }

    public static List<Mat> Segment(Mat bin)
    {
        var list = new List<Mat>();
        using var src = bin.Clone();
        Cv2.FindContours(src, out var cs, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var boxes = cs.Select(m => Cv2.BoundingRect(m))
                      .Where(b => b.Height >= bin.Rows * 0.35 && b.Width >= 2)
                      .OrderBy(b => b.X).ToList();
        int gap = Math.Max(2, (int)(bin.Rows * 0.15));
        var merged = new List<Rect>();
        foreach (var b in boxes)
        {
            if (merged.Count > 0 && b.X - (merged[^1].X + merged[^1].Width) <= gap)
            {
                var p = merged[^1];
                int x0 = Math.Min(p.X, b.X), y0 = Math.Min(p.Y, b.Y);
                int x1 = Math.Max(p.X + p.Width, b.X + b.Width), y1 = Math.Max(p.Y + p.Height, b.Y + b.Height);
                merged[^1] = new Rect(x0, y0, x1 - x0, y1 - y0);
            }
            else merged.Add(b);
            if (merged.Count >= 5) break;
        }
        foreach (var b in merged) list.Add(StdDigit(bin.SubMat(b)));
        return list;
    }

    private (string Raw, float Score) MatchDigits(Mat bin)
    {
        var stds = Segment(bin);
        try
        {
            if (stds.Count == 0 || TemplateDigitCount == 0) return ("", 0f);
            string raw = ""; float sum = 0;
            foreach (var s in stds)
            {
                var (d, sc) = BestDigit(s);
                if (d == '?') return ("", 0f);
                raw += d; sum += sc;
            }
            return (raw, sum / stds.Count);
        }
        finally { foreach (var s in stds) s.Dispose(); }
    }

    private (char, float) BestDigit(Mat std)
    {
        char best = '?'; float bs = -1;
        foreach (var (d, list) in _digitTpls)
            foreach (var tpl in list)
            {
                using var res = new Mat();
                Cv2.MatchTemplate(std, tpl, res, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(res, out _, out var max, out _, out _);
                if ((float)max > bs) { bs = (float)max; best = d; }
            }
        return bs >= 0.55f ? (best, bs) : ('?', bs);
    }

    private static Mat StdDigit(Mat src)
    {
        using var g = new Mat();
        if (src.Channels() == 3) Cv2.CvtColor(src, g, ColorConversionCodes.BGR2GRAY);
        else src.CopyTo(g);
        var bin = new Mat();
        Cv2.Threshold(g, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        if (Cv2.CountNonZero(bin) > (long)bin.Width * bin.Height / 2) Cv2.BitwiseNot(bin, bin);
        var br = Cv2.BoundingRect(bin);
        var std = new Mat(24, 36, MatType.CV_8UC1, Scalar.All(0));
        if (br.Width > 0 && br.Height > 0)
            using (var crop = bin.SubMat(br))
                Cv2.Resize(crop, std, std.Size(), 0, 0, InterpolationFlags.Linear);
        bin.Dispose();
        return std;
    }

    private static Rect ClampRect(Rect r, Mat f)
    {
        int x = Math.Clamp(r.X, 0, Math.Max(0, f.Width - 1));
        int y = Math.Clamp(r.Y, 0, Math.Max(0, f.Height - 1));
        int w = Math.Clamp(r.Width, 1, f.Width - x);
        int h = Math.Clamp(r.Height, 1, f.Height - y);
        return new Rect(x, y, w, h);
    }

    private static Rect Expand(Rect r, int pad, int fw, int fh)
    {
        int x = Math.Max(0, r.X - pad), y = Math.Max(0, r.Y - pad);
        int w = Math.Min(fw - x, r.Width + pad * 2), h = Math.Min(fh - y, r.Height + pad * 2);
        return w > 0 && h > 0 ? new Rect(x, y, w, h) : new Rect();
    }

    public void Dispose()
    {
        foreach (var (_, t, m) in _iconTpls) { t.Dispose(); m.Dispose(); }
        foreach (var l in _digitTpls.Values) foreach (var t in l) t.Dispose();
        _iconTpls.Clear(); _digitTpls.Clear();
    }
}