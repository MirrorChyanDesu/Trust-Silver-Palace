using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TrustSP.Models.VersionActivity;
using TrustSP.Services.Interfaces;
using TrustSP.Services.VersionActivity;

namespace TrustSP.Services.VersionActivity
{
    public class VersionActivityStateService : IVersionActivityStateService
    {
        private static readonly string StateDir = Path.Combine(AppContext.BaseDirectory, "UserData", "VersionActivities");
        private static readonly string StatePath = Path.Combine(StateDir, "VersionActivityState.json");
        private static readonly string BadPath = StatePath + ".bad";


        private static readonly JsonSerializerOptions JsonOptions =
            VersionActivityCatalogService.JsonOptions;

        private readonly ILogService _logService;
        private readonly object _lock = new();
        private readonly HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _likes = new(StringComparer.OrdinalIgnoreCase);

        public event EventHandler? StateChanged;

        public IReadOnlyCollection<string> Favorites => _favorites;
        public IReadOnlyCollection<string> Likes => _likes;

        public VersionActivityStateService(ILogService logService)
        {
            _logService = logService;
            LoadCore();
        }

        public bool IsFavorite(string id) =>
            !string.IsNullOrWhiteSpace(id) && _favorites.Contains(id);

        public bool IsLiked(string id) =>
            !string.IsNullOrWhiteSpace(id) && _likes.Contains(id);

        public bool ToggleFavorite(string id) => Toggle(_favorites, id, "收藏");

        public bool ToggleLike(string id) => Toggle(_likes, id, "喜欢");

        private bool Toggle(HashSet<string> set, string id, string kind)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            lock (_lock)
            {
                bool now;
                if (set.Remove(id)) now = false;
                else { set.Add(id); now = true; }

                SaveCore();
                _logService.Log($"[版本活动] {kind} {id} → {(now ? "开" : "关")}");
                StateChanged?.Invoke(this, EventArgs.Empty);
                return now;
            }
        }

        private void LoadCore()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(StatePath))
                    {
                        var state = JsonSerializer.Deserialize<UserActivityState>(File.ReadAllText(StatePath), JsonOptions);
                        if (state != null)
                        {
                            foreach (var id in state.Favorites)
                                if (!string.IsNullOrWhiteSpace(id)) _favorites.Add(id);
                            foreach (var id in state.Likes)
                                if (!string.IsNullOrWhiteSpace(id)) _likes.Add(id);
                        }
                    }
                    // 文件不存在 = 首次运行：保持空集合，首次 Toggle 自然落盘
                }
                catch (Exception ex)
                {
                    // 损坏兜底：备份 .bad 后重建默认
                    TryBackupBad(ex);
                    _favorites.Clear();
                    _likes.Clear();
                }
            }
        }

        private void SaveCore()
        {
            try
            {
                Directory.CreateDirectory(StateDir);
                var snapshot = new UserActivityState
                {
                    // 排序后输出：文件内容稳定，diff 友好
                    Favorites = _favorites.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                    Likes = _likes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                };
                var tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
                File.Move(tmp, StatePath, overwrite: true);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[版本活动] 用户状态保存失败: {ex.Message}");
            }
        }

        private void TryBackupBad(Exception cause)
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    File.Copy(StatePath, BadPath, overwrite: true);
                    _logService.LogWarning(
                        $"[版本活动] 用户状态文件损坏，已备份为 {Path.GetFileName(BadPath)} 并重建默认。原因: {cause.Message}");
                }
            }
            catch (Exception bex)
            {
                _logService.LogError($"[版本活动] 状态文件备份失败: {bex.Message}");
            }
        }
    }
}
