using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Triggers
{
    /// <summary>环合单帧结果(JS vision.HuanHe 的数据源)。</summary>
    public sealed record HuanHeResult(string Element, bool Full, double Ratio, double Percent)
    {
        public static readonly HuanHeResult Empty = new("?", false, 0, 0);
    }

    /// <summary>
    /// 环合检测(生产版)——与 Tests 标定工具同一算法,实测数据直迁。
    /// 元素判定:圈心均色 vs 6元素×空/满 12条基线最近邻;暗/魂用"G通道最小"裁决
    /// (紫色=品红系G垫底,蓝色=魂G居中;BGR/RGB排布下第2通道恒为G,与通道顺序无关)。
    /// 判满:图标外圈白色进度环占比(内0.60/外1.05,白≥190),≥0.15且连续3帧翻转。
    /// 进度:占比/满值参考0.227,夹到0~1。
    /// ROI 默认 710,990,45,45(1080P 逻辑坐标;JS 路径的帧经 NteRenderContextManager 归一化)。
    /// 配置:exe 旁 huanhe_config.json 可覆盖全部参数;缺失用内置标定默认值。
    /// </summary>
    public sealed class HuanHeDetector
    {
        private sealed class HuanHeConfig
        {
            public int RoiX { get; set; } = 710;
            public int RoiY { get; set; } = 990;
            public int RoiWidth { get; set; } = 45;
            public int RoiHeight { get; set; } = 45;
            public bool AnchorRight { get; set; } = false;      // 帧宽≠1920 时贴右缘(默认关:归一化帧恒 1920)
            public double CircleInnerRatio { get; set; } = 0.60;   // 圈心均色采样内缩比(避开白环像素)
            public double RingInnerRatio { get; set; } = 0.60;     // 白环内半径比
            public double RingOuterRatio { get; set; } = 1.05;     // 白环外半径比
            public byte RingWhiteMin { get; set; } = 190;          // 白像素阈值
            public double RingFullThreshold { get; set; } = 0.15;  // 满:占比≥15%(实测满0.227/空0.00)
            public int RingConfirmFrames { get; set; } = 3;        // 防抖:连续N帧一致才翻转
            public double RingFullReferenceRatio { get; set; } = 0.227; // 满值参考→进度估算
            public double ElementMatchDist { get; set; } = 120;    // 基线最近邻距离上限
            public Dictionary<string, string> EmptyColors { get; set; } = new();
            public Dictionary<string, string> FullColors { get; set; } = new();
        }

        // ===== 内置默认 = Tests 标定实测值(JSON 缺失时兜底;重标定后两处同步更新) =====
        // 注:灵-空 为 38% 环时采集的近似值,Tests 实测可用;有空环时可在测试工具补采
        private static readonly Dictionary<string, string> DefEmpty = new()
        {
            ["暗"] = "#A87292",
            ["咒"] = "#B43948",
            ["魂"] = "#4E5976",
            ["灵"] = "#516B62",
            ["光"] = "#897673",
            ["相"] = "#906838",
        };
        private static readonly Dictionary<string, string> DefFull = new()
        {
            ["暗"] = "#A7759F",
            ["咒"] = "#C8394D",
            ["魂"] = "#757C9A",
            ["灵"] = "#448477",
            ["光"] = "#9A8C88",
            ["相"] = "#A17B3D",
        };

        private static readonly string[] ConfigProbePaths =
        {
            "huanhe_config.json",
            Path.Combine(AppContext.BaseDirectory, "huanhe_config.json"),
        };

        private readonly ILogService _log;
        private readonly HuanHeConfig _cfg;
        private readonly Dictionary<string, Vec3f> _emptyBases = new();
        private readonly Dictionary<string, Vec3f> _fullBases = new();
        private readonly Queue<bool> _ringHist = new();
        private bool? _ringSticky;

        public Rect LastRoi { get; private set; }

        public HuanHeDetector(ILogService log)
        {
            _log = log;
            _cfg = LoadConfig();
            if (_cfg.EmptyColors.Count == 0) _cfg.EmptyColors = DefEmpty;
            if (_cfg.FullColors.Count == 0) _cfg.FullColors = DefFull;
            foreach (var (el, hex) in _cfg.EmptyColors)
                if (TryHex(hex, out var b, out var g, out var r)) _emptyBases[el] = new Vec3f(b, g, r);
            foreach (var (el, hex) in _cfg.FullColors)
                if (TryHex(hex, out var b, out var g, out var r)) _fullBases[el] = new Vec3f(b, g, r);
            bool fromJson = File.Exists(ConfigProbePaths[0]) || File.Exists(ConfigProbePaths[1]);
            _log.LogInfo($"[环合] 上线 | ROI=({_cfg.RoiX},{_cfg.RoiY},{_cfg.RoiWidth},{_cfg.RoiHeight})" +
                         $" | 白环≥{_cfg.RingFullThreshold:P0} 连续{_cfg.RingConfirmFrames}帧" +
                         $" | 基线{_emptyBases.Count}空/{_fullBases.Count}满" +
                         $" | 来源={(fromJson ? "huanhe_config.json" : "内置标定默认值")}");
        }

        private static HuanHeConfig LoadConfig()
        {
            foreach (var p in ConfigProbePaths)
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    var cfg = JsonSerializer.Deserialize<HuanHeConfig>(File.ReadAllText(p));
                    if (cfg != null && cfg.RoiWidth > 4 && cfg.RoiHeight > 4) return cfg;
                }
                catch { /* 坏文件走默认 */ }
            }
            return new HuanHeConfig();
        }

        private static bool TryHex(string? hex, out float b, out float g, out float r)
        {
            b = g = r = 0;
            var h = (hex ?? "").TrimStart('#');
            if (h.Length != 6) return false;
            try
            {
                r = Convert.ToByte(h[..2], 16);
                g = Convert.ToByte(h.Substring(2, 2), 16);
                b = Convert.ToByte(h[4..], 16);
                return true;
            }
            catch { return false; }
        }

        /// <summary>分析一帧。返回元素/判满/占比/进度;帧无效返回 Empty。</summary>
        public HuanHeResult Analyze(Mat frame)
        {
            if (frame == null || frame.Empty()) { ResetRing(); return HuanHeResult.Empty; }
            try
            {
                int cw = frame.Width, ch = frame.Height;
                if (cw < _cfg.RoiWidth || ch < _cfg.RoiHeight) { ResetRing(); return HuanHeResult.Empty; }
                LastRoi = ComputeRoi(cw, ch);

                // ① 圈心均色(内缩,只取环内圆面,白环像素不掺进元素色)
                double ir = Math.Clamp(_cfg.CircleInnerRatio, 0.1, 1.0);
                int iw = Math.Max(1, (int)(_cfg.RoiWidth * ir));
                int ih = Math.Max(1, (int)(_cfg.RoiHeight * ir));
                string elem;
                using (var roi = new Mat(frame, LastRoi))
                using (var center = new Mat(roi, new Rect((LastRoi.Width - iw) / 2, (LastRoi.Height - ih) / 2, iw, ih)))
                {
                    var mean = Cv2.Mean(center);
                    elem = MatchElement(mean[0], mean[1], mean[2]); // B,G,R
                }

                // ② 白环占比 → 进度 → 防抖判满
                double white = MeasureRing(frame);
                double percent = _cfg.RingFullReferenceRatio > 0.01
                    ? Math.Clamp(white / _cfg.RingFullReferenceRatio, 0, 1) : 0;
                bool raw = white >= _cfg.RingFullThreshold;
                _ringHist.Enqueue(raw);
                int need = Math.Max(1, _cfg.RingConfirmFrames);
                while (_ringHist.Count > need) _ringHist.Dequeue();
                if (_ringHist.Count >= need && _ringHist.Distinct().Count() == 1) _ringSticky = raw;

                return new HuanHeResult(elem, _ringSticky ?? raw, white, percent);
            }
            catch (Exception ex)
            {
                _log.LogError($"[环合] Analyze 异常: {ex.Message}");
                ResetRing();
                return HuanHeResult.Empty;
            }
        }

        private string MatchElement(double b, double g, double r)
        {
            string? best = null;
            double bd = Math.Max(1, _cfg.ElementMatchDist);
            foreach (var (el, v) in _emptyBases) { double d = Dist(b, g, r, v); if (d < bd) { bd = d; best = el; } }
            foreach (var (el, v) in _fullBases) { double d = Dist(b, g, r, v); if (d < bd) { bd = d; best = el; } }
            if (best == null) return "?";
            // 暗/魂裁决(与 Tests 实测补丁一致):紫=品红系,G 三通道最小;蓝=魂,G 居中。
            // BGR/RGB 两种排布下第 2 通道恒为 G,只看 G 是否最小,不赌通道顺序。
            if (best is "暗" or "魂")
                best = (g < b && g < r) ? "暗" : "魂";
            return best;
        }

        private static double Dist(double b, double g, double r, Vec3f v)
        {
            double db = b - v.Item0, dg = g - v.Item1, dr = r - v.Item2;
            return Math.Sqrt(db * db + dg * dg + dr * dr);
        }

        private double MeasureRing(Mat frame)
        {
            double cx = LastRoi.X + LastRoi.Width / 2.0, cy = LastRoi.Y + LastRoi.Height / 2.0;
            int rOut = Math.Max(3, (int)(LastRoi.Width * _cfg.RingOuterRatio / 2));
            int rIn = Math.Max(1, (int)(LastRoi.Width * _cfg.RingInnerRatio / 2));
            if (rOut <= rIn + 1) return 0;
            var box = ClampRect(new Rect((int)cx - rOut, (int)cy - rOut, rOut * 2, rOut * 2), frame);
            if (box.Width < 4 || box.Height < 4) return 0;
            using var sub = frame.SubMat(box);
            using var annulus = new Mat(sub.Size(), MatType.CV_8UC1, Scalar.All(0));
            var c = new Point((int)(cx - box.X), (int)(cy - box.Y));
            Cv2.Circle(annulus, c, rOut, Scalar.All(255), -1);
            Cv2.Circle(annulus, c, rIn, Scalar.All(0), -1);
            // 白环占比 = 环带遮罩内亮像素占比（找色/判亮统一走 ColorMatcher）
            return ColorMatcher.BrightRatioInMask(sub, new Rect(0, 0, sub.Width, sub.Height), _cfg.RingWhiteMin, annulus);
        }

        private Rect ComputeRoi(int cw, int ch)
        {
            int x = _cfg.AnchorRight ? _cfg.RoiX + (cw - 1920) : _cfg.RoiX;
            x = Math.Clamp(x, 0, cw - _cfg.RoiWidth);
            int y = Math.Clamp(_cfg.RoiY, 0, ch - _cfg.RoiHeight);
            return new Rect(x, y, _cfg.RoiWidth, _cfg.RoiHeight);
        }

        private static Rect ClampRect(Rect r, Mat f)
        {
            int x = Math.Clamp(r.X, 0, Math.Max(0, f.Width - 1));
            int y = Math.Clamp(r.Y, 0, Math.Max(0, f.Height - 1));
            int w = Math.Clamp(r.Width, 1, f.Width - x);
            int h = Math.Clamp(r.Height, 1, f.Height - y);
            return new Rect(x, y, w, h);
        }

        private void ResetRing() { _ringHist.Clear(); _ringSticky = null; }

        /// <summary>预览叠加(ROI 框 + 判满变色),接引擎画面对照用。</summary>
        public void DrawDebug(Mat frame)
        {
            if (frame == null || frame.Empty()) return;
            try
            {
                LastRoi = ComputeRoi(frame.Width, frame.Height);
                Cv2.Rectangle(frame, LastRoi, _ringSticky == true ? Scalar.LimeGreen : Scalar.Gray, 2);
                Cv2.PutText(frame, "HuanHe", new Point(LastRoi.X, Math.Max(14, LastRoi.Y - 6)),
                    HersheyFonts.HersheySimplex, 0.55, Scalar.LimeGreen, 1);
            }
            catch { /* 调试绘制不影响主流程 */ }
        }
    }
}
