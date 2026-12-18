using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using TrustSP.Models.VersionActivity;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.VersionActivity
{
    public class VersionActivityCatalogService : IVersionActivityCatalogService
    {
        private const string OfficialFileName = "activities.json";
        private const string TestFileName = "activities.test.json";

        /// <summary>目录 json 属玩家数据区，存 UserData/VersionActivities/</summary>
        private static readonly string CatalogDir =
            Path.Combine(AppContext.BaseDirectory, "UserData", "VersionActivities");

        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly ILogService _logService;
        private readonly IConfigService _configService;
        private readonly object _lock = new();
        private List<VersionActivityInfo> _activities = new();

        public event EventHandler? CatalogChanged;

        public IReadOnlyList<VersionActivityInfo> Activities => _activities;

        public VersionActivityCatalogService(ILogService logService, IConfigService configService)
        {
            _logService = logService;
            _configService = configService;
            LoadCore();
        }

        public VersionActivityInfo? FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_lock)
                return _activities.FirstOrDefault(a =>
                    string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public void Reload()
        {
            LoadCore();
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }

        private void LoadCore()
        {
            lock (_lock)
            {
                var list = new List<VersionActivityInfo>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // ① 官方目录：缺失只告警，页面走空态，不炸
                AppendFile(Path.Combine(CatalogDir, OfficialFileName), seen, list, official: true);

                // ② 测试目录：物理隔离，仅开发者可见（判据与 App.xaml.cs 的 VerboseEnabled 一致）
                if (_configService.Load().IsDeveloperMode || Debugger.IsAttached)
                {
                    AppendFile(Path.Combine(CatalogDir, TestFileName), seen, list, official: false);
                }

                // ③ 排序：Current 优先 → 版本倒序 → SortOrder 升序 → 名称兜底
                _activities = list
                    .OrderByDescending(a => a.StageKind == VersionStage.Current)
                    .ThenByDescending(a => a, VersionComparer.Instance)
                    .ThenBy(a => a.SortOrder)
                    .ThenBy(a => a.Title, StringComparer.CurrentCulture)
                    .ToList();
            }
        }

        private void AppendFile(string path, HashSet<string> seen, List<VersionActivityInfo> sink, bool official)
        {
            string file = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                _logService.LogWarning(official
                    ? $"[版本活动] 官方目录缺失: {path}（页面将显示空态）"
                    : $"[版本活动] 测试目录不存在，跳过: {path}");
                return;
            }

            VersionActivityCatalog? catalog;
            try
            {
                catalog = JsonSerializer.Deserialize<VersionActivityCatalog>(File.ReadAllText(path), JsonOptions);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[版本活动] 目录解析失败({file}): {ex.Message}");
                return;
            }

            if (catalog?.Activities == null) return;

            foreach (var info in catalog.Activities)
            {
                if (!Validate(info, seen, official, file)) continue;
                sink.Add(info);
            }

            // stage 铁律：分类一律以 stage 为准，currentVersion 仅作展示。
            // 两者不一致时只打日志提醒人工核对，绝不自动改行为。
            var currentItems = catalog.Activities
                .Where(a => a.Enabled &&
                            string.Equals(a.Stage, nameof(VersionStage.Current), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (currentItems.Count > 0 &&
                !string.IsNullOrEmpty(catalog.CurrentVersion) &&
                currentItems.Any(a => !string.Equals(a.Version, catalog.CurrentVersion, StringComparison.OrdinalIgnoreCase)))
            {
                _logService.LogWarning(
                    $"[版本活动] {file}: currentVersion({catalog.CurrentVersion}) 与部分 Current 条目的 version 不一致。" +
                    "分类一律以 stage 为准，currentVersion 仅作展示 —— 请人工核对目录 json。");
            }
        }

        /// <summary>单条校验：Id 唯一非空、Title/Version 必填、stage 合法、Enabled 过滤。失败打日志并跳过该条。</summary>
        private bool Validate(VersionActivityInfo info, HashSet<string> seen, bool official, string file)
        {
            string src = official ? "官方" : "测试";
            if (info == null) return false;

            if (string.IsNullOrWhiteSpace(info.Id))
            {
                _logService.LogWarning($"[版本活动] {src}目录({file}) 存在空 Id 条目，已跳过");
                return false;
            }
            if (!seen.Add(info.Id))
            {
                _logService.LogWarning($"[版本活动] {src}目录({file}) Id 重复: {info.Id}，已跳过后出现的条目");
                return false;
            }
            if (string.IsNullOrWhiteSpace(info.Title) || string.IsNullOrWhiteSpace(info.Version))
            {
                _logService.LogWarning($"[版本活动] {src}目录({file}) 条目 {info.Id} 缺少 Title/Version，已跳过");
                return false;
            }
            if (!Enum.TryParse<VersionStage>(info.Stage, ignoreCase: true, out var stage) ||
                (stage != VersionStage.Current && stage != VersionStage.History))
            {
                _logService.LogWarning(
                    $"[版本活动] {src}目录({file}) 条目 {info.Id} stage 非法: \"{info.Stage}\"（仅允许 Current/History），已跳过");
                return false;
            }
            if (!info.Enabled) return false; // 设计即隐藏，静默过滤

            info.StageKind = stage;
            return true;
        }

        /// <summary>版本倒序比较：能解析成 System.Version 的按数字比，否则按字符串兜底。</summary>
        private sealed class VersionComparer : IComparer<VersionActivityInfo>
        {
            public static readonly VersionComparer Instance = new();

            public int Compare(VersionActivityInfo? x, VersionActivityInfo? y)
            {
                var vx = Version.TryParse(x?.Version, out var a) ? a : null;
                var vy = Version.TryParse(y?.Version, out var b) ? b : null;
                if (vx != null && vy != null) return vy.CompareTo(vx);
                return string.Compare(y?.Version, x?.Version, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
