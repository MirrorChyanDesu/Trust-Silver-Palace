using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.Toolkit
{
    /// <summary>取色器单点状态(纯数据,列表整体替换)。</summary>
    public sealed class DevToolsPickState
    {
        public bool Enabled { get; set; }
        public string Logical { get; set; } = "";
        public string RgbHex { get; set; } = "";
        public string Bias { get; set; } = "000000";
    }

    /// <summary>
    /// 开发者工具(取色器+截图器)配置,挂在 AppConfig.DevTools 下。
    /// ConfigService.HookAutoSave 已挂钩本对象:标量属性一改 500ms 自动落盘 config.json。
    /// </summary>
    public partial class DevToolsConfig : ObservableObject
    {
        // —— 取色器 ——
        [ObservableProperty] private int _previewIntervalMs = 500;
        public List<DevToolsPickState> Picks { get; set; } = new();

        // —— 截图器 ——
        [ObservableProperty] private int _fillTolerance = 10;
        [ObservableProperty] private int _cropTolerance = 10;
        [ObservableProperty] private int _binThreshold = 128;
        /// <summary>画笔宽度(px)，1~100，默认 6。</summary>
        [ObservableProperty] private int _brushWidth = 6;
        public List<string> EditorColors { get; set; } = new();

        // —— 截图器：自动保存（相对路径基于 exe 目录解析） ——
        public const string DefaultAutoSavePath = @"UserData\DeveloperTools\DeveloperTools_Image";

        /// <summary>勾选后每次截图自动落盘；取消勾选时行为与旧版完全一致。</summary>
        [ObservableProperty] private bool _autoSave;
        /// <summary>每次截图张数 1~10，默认 1。</summary>
        [ObservableProperty] private int _autoSaveCount = 1;
        /// <summary>连拍帧间隔 50~5000ms，张数=1 时不生效。</summary>
        [ObservableProperty] private int _autoSaveIntervalMs = 500;
        /// <summary>保存目录；留空或默认值时沿用原有 UserData 根查找逻辑。</summary>
        [ObservableProperty] private string _autoSavePath = DefaultAutoSavePath;

        // —— 图像编辑器：多级撤销 ——
        /// <summary>多级撤销/重做最大步数，1~50，默认 20（对齐 Photoshop 默认 20 步）。</summary>
        [ObservableProperty] private int _undoDepth = 20;


        // —— 图像编辑器：图集导出 ——
        /// <summary>图集导出帧间距(px)，0~100，默认 10（对齐 nte_starsign 样例）。</summary>
        [ObservableProperty] private int _atlasExportGap = 10;
    }


    public static class DevToolsLegacyMigrator
    {
        private static readonly string LegacyPath =
            Path.Combine(AppContext.BaseDirectory, "UserData", "DevToolsState.json");

        private sealed class LegacyPick
        { public bool Enabled { get; set; } public string Logical { get; set; } = ""; public string RgbHex { get; set; } = ""; public string Bias { get; set; } = "000000"; }

        private sealed class LegacyState
        {
            public int PreviewIntervalMs { get; set; } = 500;
            public List<LegacyPick> Picks { get; set; } = new();
            public List<string> EditorColors { get; set; } = new();
            public int FillTolerance { get; set; } = 10;
            public int CropTolerance { get; set; } = 10;
            public int BinThreshold { get; set; } = 128;
        }

        public static bool TryMigrate(DevToolsConfig target)
        {
            try
            {
                if (target.Picks.Count > 0 || target.EditorColors.Count > 0) return false; 
                if (!File.Exists(LegacyPath)) return false;
                var json = File.ReadAllText(LegacyPath);
                if (string.IsNullOrWhiteSpace(json)) return false;
                var old = JsonSerializer.Deserialize<LegacyState>(json);
                if (old == null) return false;

                target.PreviewIntervalMs = Math.Clamp(old.PreviewIntervalMs, 50, 2000);
                target.FillTolerance = Math.Clamp(old.FillTolerance, 0, 100);
                target.CropTolerance = Math.Clamp(old.CropTolerance, 0, 255);
                target.BinThreshold = Math.Clamp(old.BinThreshold, 0, 255);
                target.Picks = old.Picks
                    .Select(p => new DevToolsPickState { Enabled = p.Enabled, Logical = p.Logical, RgbHex = p.RgbHex, Bias = p.Bias })
                    .ToList();
                target.EditorColors = old.EditorColors.Take(50).ToList();
                return true;
            }
            catch { return false; }
        }
    }
}