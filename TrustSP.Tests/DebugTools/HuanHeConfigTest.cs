using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using OpenCvSharp;

namespace TrustSP.Tests.DebugTools;

/// <summary>环合调试配置。坐标为当前分辨率下的绝对值;换分辨率后用菜单[2]重新校准。</summary>
public sealed class HuanHeConfigTest
{
    // —— 图标 ROI(默认 710,990,45,45)——
    public int IconX { get; set; } = 710;
    public int IconY { get; set; } = 990;
    public int IconW { get; set; } = 45;
    public int IconH { get; set; } = 45;

    // —— 数字区 ——
    public int DigitGap { get; set; } = 10;
    public int DigitW { get; set; } = 65;
    public int DigitH { get; set; } = 40;
    public bool ManualDigit { get; set; }
    public int DigitMx { get; set; }
    public int DigitMy { get; set; }
    public int DigitMw { get; set; }
    public int DigitMh { get; set; }

    // —— 检测参数 ——
    public int ConfirmFrames { get; set; } = 5;
    public double IconScoreThreshold { get; set; } = 0.70;
    public double ColorScoreThreshold { get; set; } = 0.75;
    public int SearchRadius { get; set; } = 12;
    public string IconColorHex { get; set; } = "#491B39";
    public double DigitZoom { get; set; } = 3.0;
    public int BinThreshold { get; set; } = 0;

    // ——   数字识别总开关(默认关:白环判满用不到;D 键切换) ——
    public bool UseDigitOcr { get; set; } = false;

    // ——   自动保存防垃圾(加载画面/切角色时的翻转不落盘) ——
    public bool AutoSaveRequireStable { get; set; } = true;
    public double AutoSaveMaxBriRange { get; set; } = 25;   // 亮度历史极差>此值=画面剧变,不存
    public int AutoSaveCooldownMs { get; set; } = 1500;     // 两次自动保存最小间隔

    // ——   模板来源:主项目 Assets 官方图标(文件名=元素名,原样使用不改名) ——
    public string GameIconDir { get; set; } = "Assets/Nte_CharacterAttributes";
    public bool ResizeTemplateToRoi { get; set; } = true;   // 资源图任意分辨率,自动缩到 ROI 尺寸

    // ——   白色进度环判满(主判据) ——
    public bool UseRingDetection { get; set; } = true;
    public double RingInnerRatio { get; set; } = 0.60;
    public double RingOuterRatio { get; set; } = 1.05;
    public byte RingWhiteMin { get; set; } = 190;
    public double RingFullThreshold { get; set; } = 0.15;       // 实测:满0.227/少量0.075/空0.00
    public int RingConfirmFrames { get; set; } = 3;             // 防抖:连续N帧一致才翻转
    public double RingFullReferenceRatio { get; set; } = 0.227; // 满值参考,用于百分比估算
    public bool UseTemplateMask { get; set; } = true;           // 模板圆形掩模(四角背景不参与)

    // —— 圈内颜色判满(辅助) ——
    public bool UseCircleFullDetection { get; set; } = true;
    public double CircleInnerRatio { get; set; } = 0.6;
    public int CircleHistorySize { get; set; } = 30;
    public double CircleFlashThreshold { get; set; } = 10.0;
    public double CircleBaselineMargin { get; set; } = 0.85;
    public double CircleMaxFullDist { get; set; } = 0;
    public double CircleElementMatchDist { get; set; } = 120;
    public Dictionary<string, string> CircleEmptyColors { get; set; } = new();
    public Dictionary<string, string> CircleFullColors { get; set; } = new();

    // —— 路径 ——
    public string IconTemplateDir { get; set; } = "TestAssets/HuanHe/icons";
    public string DigitTemplateDir { get; set; } = "TestAssets/HuanHe/digits";
    public string SampleDir { get; set; } = "TestAssets/HuanHe/samples";
    public bool AutoSaveOnChange { get; set; } = true;

    public static bool TryParseHexBgr(string? hex, out Vec3b bgr)
    {
        bgr = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var h = hex.TrimStart('#');
        if (h.Length != 6) return false;
        try
        {
            byte r = Convert.ToByte(h[..2], 16);
            byte g = Convert.ToByte(h.Substring(2, 2), 16);
            byte b = Convert.ToByte(h[4..], 16);
            bgr = new Vec3b(b, g, r);
            return true;
        }
        catch { return false; }
    }

    public static string ToHex(Vec3b c) => $"#{c.Item2:X2}{c.Item1:X2}{c.Item0:X2}";

    public Rect IconRoi => new(IconX, IconY, IconW, IconH);
    public void SetIconRoi(Rect r) { IconX = r.X; IconY = r.Y; IconW = r.Width; IconH = r.Height; }
    public Rect DigitRoi => ManualDigit ? new Rect(DigitMx, DigitMy, DigitMw, DigitMh) : HuanHeDetectorTest.DeriveDigitRoi(IconRoi, this);
    public void SetDigitRoi(Rect r) { ManualDigit = true; DigitMx = r.X; DigitMy = r.Y; DigitMw = r.Width; DigitMh = r.Height; }

    public static string ConfigPath { get; } = Path.Combine("TestAssets", "HuanHe", "config.json");

    public static HuanHeConfigTest Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<HuanHeConfigTest>(File.ReadAllText(ConfigPath)) ?? new HuanHeConfigTest();
        }
        catch { }
        return new HuanHeConfigTest();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }
}
