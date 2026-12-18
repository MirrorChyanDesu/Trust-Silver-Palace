using System;
using System.IO;
using System.Text.Json;
using TrustSP.Models.Activities.CoffeeWorkshop;
using TrustSP.Services.Interfaces;

namespace TrustSP.Helpers.Activity
{
    /// <summary>
    /// ROI/清单/真值表的唯一读取入口。启动时从 Assets/CoffeeWorkshop/Data 加载，之后全局只读。
    /// 代码里禁止魔法坐标——所有坐标/阈值/模板键都从这里取。
    /// </summary>
    public static class RoiCatalog
    {
        private static readonly object _lock = new();
        private static GameRoi? _roi;
        private static TemplateManifest? _manifest;
        private static CoffeeOrderIndex? _orderIndex;
        private static string _dataDir = "";

        public static bool IsLoaded { get; private set; }
        public static string DataDir => _dataDir;

        public static GameRoi Roi => _roi ?? throw new InvalidOperationException("[咖啡工坊] ROI 尚未加载");
        public static TemplateManifest Manifest => _manifest ?? throw new InvalidOperationException("[咖啡工坊] manifest 尚未加载");
        public static CoffeeOrderIndex OrderIndex => _orderIndex ?? throw new InvalidOperationException("[咖啡工坊] 订单真值表尚未加载");

        /// <summary>由 DI 根在启动时调用一次。重复调用幂等。</summary>
        public static void Load(ILogService log)
        {
            lock (_lock)
            {
                if (IsLoaded) return;
                _dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "CoffeeWorkshop", "Data");
                try
                {
                    _roi = Read<GameRoi>("roi.json");
                    _manifest = Read<TemplateManifest>("manifest.json");
                    _orderIndex = Read<CoffeeOrderIndex>("coffee_order_index.json");
                    IsLoaded = true;
                    log.LogInfo($"[咖啡工坊] 资源加载成功：ROI v{_roi.Version} / 模板 {_manifest.OrderBarTemplates.Count} / 真值组合 {_orderIndex.Compositions.Count}");
                }
                catch (Exception ex)
                {
                    log.LogError($"[咖啡工坊] 资源加载失败: {ex.Message}（路径 {_dataDir}）");
                }
            }
        }

        private static T Read<T>(string name)
        {
            var path = Path.Combine(_dataDir, name);
            if (!File.Exists(path)) throw new FileNotFoundException($"缺少资源文件: {path}");
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException($"解析失败: {path}");
        }
    }
}
