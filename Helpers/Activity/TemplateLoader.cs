using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using OpenCvSharp;
using TrustSP.Services.Interfaces;

namespace TrustSP.Helpers.Activity
{
    /// <summary>
    /// 咖啡工坊模板加载：数据源只有一个图集 —— Assets\CoffeeWorkshop\CoffeeWorkshop.png + CoffeeWorkshop.json
    /// （PSD 导出格式：键名 → x/y/w/h）。整图按坐标切块，键 = 图集里的图层名。
    ///
    /// [2026-12-15 换源] 旧的 Templates\{OrderBar,Panel,UI} + go\ 目录全部停用。实测图集里的物品图标是从实机
    /// 截图 1:1 裁下来的（订单栏 bean_wine 与实机同位置 0 像素差异，NCC=1.000），所以读单走单尺度即满分；
    /// 制作面板把同一张图放大约 1.3 倍渲染，面板找图仍由 LocateInFrame 的多尺度扫描吸收。
    ///
    /// 键名别名：图集用可读名（Circle/CheckMark/Reset/Remake），流程代码里沿用旧键（1yixuanzhong/yes），
    /// 这里双向注册，避免为改名去动一堆调用点。
    /// </summary>
    public class TemplateLoader
    {
        private readonly ILogService _log;
        private readonly string _atlasDir;

        private readonly Dictionary<string, List<Mat>> _byKey = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Mat>> _byKeyColor = new(StringComparer.OrdinalIgnoreCase);
        // 面板专用字典：与上面的键同源（一套图两处共用），保留接口兼容旧调用点。
        private readonly Dictionary<string, List<Mat>> _byKeyPanel = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Mat>> _byKeyPanelColor = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>图集图层名 → 流程代码里沿用的旧键（可多个）。</summary>
        private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Circle"] = new[] { "1yixuanzhong" },
            ["CheckMark"] = new[] { "yes" },
            ["Reset"] = new[] { "reset" },
            ["Remake"] = new[] { "remake" },
        };

        public TemplateLoader(ILogService log)
        {
            _log = log;
            _atlasDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "CoffeeWorkshop");
        }

        public void LoadAll()
        {
            _byKey.Clear();
            _byKeyColor.Clear();
            _byKeyPanel.Clear();
            _byKeyPanelColor.Clear();

            string png = Path.Combine(_atlasDir, "CoffeeWorkshop.png");
            string json = Path.Combine(_atlasDir, "CoffeeWorkshop.json");
            if (!File.Exists(png) || !File.Exists(json))
            {
                _log.LogError($"[咖啡工坊] 图集缺失：{png} 或 {json}");
                return;
            }

            try
            {
                using var sheetGray = Cv2.ImRead(png, ImreadModes.Grayscale);
                using var sheetColor = Cv2.ImRead(png, ImreadModes.Color);
                if (sheetGray.Empty() || sheetColor.Empty())
                {
                    _log.LogError($"[咖啡工坊] 图集读取失败：{png}");
                    return;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                var entries = new List<(string Name, bool Variant, Mat Gray, Mat Color)>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var el = prop.Value;
                    if (!el.TryGetProperty("x", out var jx) || !el.TryGetProperty("w", out var jw)) continue;
                    int x = jx.GetInt32(), y = el.GetProperty("y").GetInt32();
                    int w = jw.GetInt32(), h = el.GetProperty("h").GetInt32();
                    if (w <= 2 || h <= 2) { _log.LogWarning($"[咖啡工坊] 图集 {prop.Name} 尺寸异常 {w}x{h}，已跳过"); continue; }
                    if (x < 0 || y < 0 || x + w > sheetGray.Width || y + h > sheetGray.Height)
                    {
                        _log.LogWarning($"[咖啡工坊] 图集 {prop.Name} 坐标越界，已跳过");
                        continue;
                    }

                    var rect = new Rect(x, y, w, h);
                    using var g = new Mat(sheetGray, rect);
                    using var c = new Mat(sheetColor, rect);
                    entries.Add((prop.Name, IsVariantName(prop.Name), g.Clone(), c.Clone()));
                }

                // 按「键」归组：基准图块（订单栏 1:1）与 _btu 变体（制作面板专用裁切）分开存。
                // 订单栏/通用找图只用基准图块；制作面板优先用 _btu 变体（面板 1:1 裁切，尺度 1.00 即命中，速度快且分数高）。
                int keys = 0;
                var groups = new Dictionary<string, (List<Mat> BaseGray, List<Mat> BaseColor, List<Mat> VarGray, List<Mat> VarColor)>();
                foreach (var e in entries)
                {
                    foreach (string key in KeysOf(e.Name))
                    {
                        if (!groups.TryGetValue(key, out var g))
                        {
                            g = (new List<Mat>(), new List<Mat>(), new List<Mat>(), new List<Mat>());
                            groups[key] = g;
                            keys++;
                        }
                        if (e.Variant) { g.VarGray.Add(e.Gray); g.VarColor.Add(e.Color); }
                        else { g.BaseGray.Add(e.Gray); g.BaseColor.Add(e.Color); }
                    }
                }

                foreach (var kv in groups)
                {
                    var g = kv.Value;
                    _byKey[kv.Key] = g.BaseGray.Count > 0 ? g.BaseGray : g.VarGray;
                    _byKeyColor[kv.Key] = g.BaseColor.Count > 0 ? g.BaseColor : g.VarColor;
                    _byKeyPanel[kv.Key] = g.VarGray.Count > 0 ? g.VarGray : g.BaseGray;
                    _byKeyPanelColor[kv.Key] = g.VarColor.Count > 0 ? g.VarColor : g.BaseColor;
                }

                int panelOnly = groups.Count(k => k.Value.VarGray.Count > 0);
                _log.LogInfo($"[咖啡工坊] 图集加载完成：{entries.Count} 张图块 / {keys} 个键（其中 {panelOnly} 个键带面板专用 _btu 图块；来源 CoffeeWorkshop.png+json，旧 Templates/go 目录已停用）");
            }
            catch (Exception ex)
            {
                _log.LogError($"[咖啡工坊] 图集解析异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 图集图层名 → 该键本身 + 旧别名。
        /// 名字尾部 "_btu"（面板专用裁切，如 bean_fruit_btu）或 "_数字" 视为同一物件的变体图块
        /// （归入原键名），这样一个键下可以同时挂「订单栏小图块」和「制作面板 1:1 图块」两套尺寸。
        /// </summary>
        private static IEnumerable<string> KeysOf(string spriteName)
        {
            string baseName = BaseNameOf(spriteName);
            yield return baseName;
            if (Aliases.TryGetValue(baseName, out var alias))
                foreach (var a in alias) yield return a;
        }

        /// <summary>去掉尾部的 "_btu" 或 "_数字"：addins_milk_btu / addins_milk_2 → addins_milk。</summary>
        private static string BaseNameOf(string spriteName)
        {
            const string BtuSuffix = "_btu";
            if (spriteName.Length > BtuSuffix.Length &&
                spriteName.EndsWith(BtuSuffix, StringComparison.OrdinalIgnoreCase))
                return spriteName.Substring(0, spriteName.Length - BtuSuffix.Length);

            int us = spriteName.LastIndexOf('_');
            if (us <= 0 || us >= spriteName.Length - 1) return spriteName;
            for (int i = us + 1; i < spriteName.Length; i++)
                if (!char.IsDigit(spriteName[i])) return spriteName;
            return spriteName.Substring(0, us);
        }

        private static bool IsVariantName(string spriteName) =>
            !string.Equals(BaseNameOf(spriteName), spriteName, StringComparison.Ordinal);

        public IReadOnlyList<Mat> Get(string key) =>
            _byKey.TryGetValue(key, out var list) ? list : Array.Empty<Mat>();

        public IReadOnlyList<Mat> GetColor(string key) =>
            _byKeyColor.TryGetValue(key, out var list) ? list : Array.Empty<Mat>();

        public IReadOnlyList<Mat> GetPanel(string key) =>
            _byKeyPanel.TryGetValue(key, out var list) ? list : Array.Empty<Mat>();

        public IReadOnlyList<Mat> GetPanelColor(string key) =>
            _byKeyPanelColor.TryGetValue(key, out var list) ? list : Array.Empty<Mat>();

        public bool Has(string key) => _byKey.ContainsKey(key);
    }
}