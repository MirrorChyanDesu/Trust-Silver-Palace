using OpenCvSharp;
using Size = OpenCvSharp.Size;






namespace TrustSP.Services.SpearFish;

public enum FishWeapon { None, Harpoon, Net, Torpedo }

/// <summary>鱼群分析结果（坐标为当前帧像素坐标）。</summary>
public sealed record FishSwarmResult(
    bool HasFish,
    int FragmentCount,
    int FishUnitCount,
    int FragmentsInBestWindow,
    Rect BestWindow,
    Rect RoiUsed,
    FishWeapon Weapon);

/// <summary>
/// 鱼群数量识别 v4（昼夜通用版）：
/// 水域ROI随帧分辨率等比缩放 → V通道中位数作水体亮度基线
/// → 掩码=比基线亮40以上且S≥70（排白浪花）→ 闭运算 → 连通域形状过滤
/// → 质心90px聚类 → 200px滑窗密度 → 决策(单元≤2→鱼叉 / 窗≥6→鱼雷 / 窗≥3→渔网)。
/// </summary>
public sealed class SpearFishSwarmAnalyzer
{
    // 设计基准 1920×1080，实际按帧尺寸缩放（窗口模式任意分辨率均可用）
    private static readonly Rect BaseRoi = new(425, 183, 1082, 423);

    private const int RelBright = 40;    // 需比水体中位数亮多少
    private const int BrightFloor = 180; // 夜间下限，防暗水荧光噪点
    private const int SMin = 70;         // 排除白色浪花芯
    private const double ClusterRadius = 90;
    private const int WindowSize = 200, WindowStep = 40;
    private const int MinArea = 120, MaxArea = 20000, MinLongEdge = 25;

    public FishSwarmResult Analyze(Mat frameBgr)
    {
        double sx = frameBgr.Width / 1920.0, sy = frameBgr.Height / 1080.0;
        double sa = (sx + sy) / 2;

        var roi = Scale(BaseRoi, sx, sy, frameBgr.Width, frameBgr.Height);
        if (roi.Width < 40 || roi.Height < 40)
            return new FishSwarmResult(false, 0, 0, 0, default, roi, FishWeapon.None);

        using var water = new Mat(frameBgr, roi);
        using var hsv = new Mat();
        Cv2.CvtColor(water, hsv, ColorConversionCodes.BGR2HSV);
        using var vChan = new Mat(); using var sChan = new Mat();
        Cv2.ExtractChannel(hsv, vChan, 2);
        Cv2.ExtractChannel(hsv, sChan, 1);

        // 1) 水体亮度基线 = V 通道中位数（鱼占面积小，中位数≈纯水体）
        int brightMin = Math.Max(Median(vChan) + RelBright, BrightFloor);

        // 2) 掩码：相对亮度 + 有色彩（昼夜通用，白浪花因 S 低被排除）
        using var vMask = new Mat(); using var sMask = new Mat(); using var mask = new Mat();
        Cv2.Threshold(vChan, vMask, brightMin, 255, ThresholdTypes.Binary);
        Cv2.Threshold(sChan, sMask, SMin, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(vMask, sMask, mask);

        // 3) 闭运算连接断裂描边（核随分辨率缩放，保持奇数）
        int ksz = Math.Max(3, (int)(7 * sa)) | 1;
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(ksz, ksz)))
            Cv2.MorphologyEx(mask, mask, MorphTypes.Close, k);

        // 4) 连通域 + 形状过滤（阈值随分辨率缩放）
        int minArea = Math.Max(40, (int)(MinArea * sx * sy));
        int maxArea = Math.Max(500, (int)(MaxArea * sx * sy));
        int minEdge = Math.Max(10, (int)(MinLongEdge * sa));

        using var labels = new Mat(); using var stats = new Mat(); using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, cents);
        var fragments = new List<(double X, double Y)>();   // 帧坐标
        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (area < minArea || area > maxArea || Math.Max(w, h) < minEdge) continue;
            fragments.Add((cents.At<double>(i, 0) + roi.X, cents.At<double>(i, 1) + roi.Y));
        }

        // 5) 质心 90px 单链聚类 → 鱼单元
        double cr = ClusterRadius * sa;
        var units = new List<List<(double X, double Y)>>();
        foreach (var f in fragments)
        {
            bool joined = false;
            foreach (var u in units)
                if (u.Any(m => Dist(m, f) <= cr)) { u.Add(f); joined = true; break; }
            if (!joined) units.Add(new List<(double X, double Y)> { f });
        }

        // 6) 200px 滑窗密度（窗随分辨率缩放，计数与设计分辨率一致）
        int win = Math.Max(60, (int)(WindowSize * sa));
        int step = Math.Max(12, (int)(WindowStep * sa));
        int best = 0; var bestWin = new Rect(roi.X, roi.Y, win, win);
        for (int wx = roi.X; wx + win <= roi.X + roi.Width; wx += step)
            for (int wy = roi.Y; wy + win <= roi.Y + roi.Height; wy += step)
            {
                int cnt = 0;
                foreach (var (px, py) in fragments)
                    if (px >= wx && px < wx + win && py >= wy && py < wy + win) cnt++;
                if (cnt > best) { best = cnt; bestWin = new Rect(wx, wy, win, win); }
            }

        // 7) 决策：单元≤2→鱼叉；窗≥6→鱼雷；窗≥3→渔网；其余→鱼叉
        FishWeapon weapon = FishWeapon.None;
        if (fragments.Count > 0)
            weapon = units.Count <= 2 ? FishWeapon.Harpoon
                   : best >= 6 ? FishWeapon.Torpedo
                   : best >= 3 ? FishWeapon.Net
                   : FishWeapon.Harpoon;

        return new FishSwarmResult(fragments.Count > 0, fragments.Count, units.Count, best, bestWin, roi, weapon);
    }

    private static Rect Scale(Rect r, double sx, double sy, int fw, int fh)
    {
        var rect = new Rect((int)(r.X * sx), (int)(r.Y * sy),
                            (int)(r.Width * sx), (int)(r.Height * sy));
        rect.Intersect(new Rect(0, 0, fw, fh));
        return rect;
    }

    private static int Median(Mat vChan)
    {
        using var hist = new Mat();
        Cv2.CalcHist(new[] { vChan }, new[] { 0 }, null, hist, 1, new[] { 256 }, new[] { new Rangef(0f, 256f) });
        double total = (double)vChan.Width * vChan.Height, acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist.At<float>(i, 0);
            if (acc >= total / 2) return i;
        }
        return 128;
    }

    private static double Dist((double X, double Y) a, (double X, double Y) b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
