using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    public class ConfigService : IConfigService
    {
        private readonly ILogService _log;

        private readonly string _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");

        // 配置损坏/写盘失败是用户最需要知道的事：此时界面上的设置全是默认值，
        // 再自动落盘就会把真实配置覆盖掉。所以 ConfigService 必须持有日志服务把这件事报出来，
        // 而不是写 Debug.WriteLine——那一行在 Release 版本里根本不存在。
        public ConfigService(ILogService log)
        {
            _log = log;
        }

        private static readonly object _loadLock = new object();
        private static readonly object _writeLock = new object();
        private static readonly object _updateLock = new object();
        private static AppConfig? _cachedConfig;

        private readonly object _debounceLock = new object();
        private CancellationTokenSource? _saveDebounceCts;

        public AppConfig Load()
        {
            var cached = Volatile.Read(ref _cachedConfig);
            if (cached != null) return cached;

            lock (_loadLock)
            {
                cached = Volatile.Read(ref _cachedConfig);
                if (cached != null) return cached;

                try
                {
                    if (File.Exists(_configPath))
                    {
                        string json = File.ReadAllText(_configPath);
                        var config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                        HookAutoSave(config);
                        Volatile.Write(ref _cachedConfig, config);
                        return config;
                    }
                }
                catch (Exception ex)
                {
                    // 解析失败说明文件内容已损坏：原文件改名为 .corrupt 保留，而不是留在原地等下一次
                    // 自动落盘把它覆盖掉。用户改好损坏的那一处后，把备份改回 config.json 即可恢复全部设置。
                    string? backupPath = null;
                    try
                    {
                        if (File.Exists(_configPath))
                        {
                            backupPath = _configPath + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                            File.Move(_configPath, backupPath);
                        }
                    }
                    catch (Exception moveEx)
                    {
                        _log.LogError($"[配置] 读取配置失败，且备份损坏文件也失败，请立即手动复制 config.json：{moveEx.Message}");
                    }

                    _log.LogError($"[配置] 读取配置失败，本次使用默认设置。原文件已备份到：{backupPath ?? "（无文件可备份）"} | 原因：{ex.Message}");
                }

                var fallback = new AppConfig();
                HookAutoSave(fallback);
                Volatile.Write(ref _cachedConfig, fallback);
                return fallback;
            }
        }

        public void Save(AppConfig config)
        {
            lock (_loadLock)
            {
                Volatile.Write(ref _cachedConfig, config);
            }
            DebouncedSave(config);
        }

        public void Update(Action<AppConfig> mutateAction)
        {
            lock (_updateLock)
            {
                var config = Load();
                mutateAction(config);
                Save(config);
            }
        }

        // ════════════════════════════════════════════════════════════
        // 自动落盘：任何配置属性一改，500ms 防抖写盘。
        // UI 改置信度/脱战时间等 → 即时进缓存（触发器下一帧就吃到）
        //                          → 500ms 后自动写 config.json（重启不丢）
        // ════════════════════════════════════════════════════════════
        private void HookAutoSave(AppConfig config)
        {
            // 1) AppConfig 自身的平铺字段（置信度、脱战时间、各开关……）
            config.PropertyChanged += (_, _) => DebouncedSave(config);

            // 2) 嵌套任务配置对象（独立 ObservableObject，改动不冒泡，逐个挂）
            object?[] nested =
            {
                config.Fishing, config.Music, config.Paw, config.Apartment,
                config.Fountain, config.Market, config.Gift, config.VolleyballHeart,
                config.Hunt, config.Pilgrimage, config.Dps, config.Dungeon,
                config.DevTools, config.MapMatch, config.FishingCatchBattle
            };
            foreach (var n in nested)
                if (n is INotifyPropertyChanged inpc)
                    inpc.PropertyChanged += (_, _) => DebouncedSave(config);
        }

        private void DebouncedSave(AppConfig config)
        {
            lock (_debounceLock)
            {
                _saveDebounceCts?.Cancel();
                _saveDebounceCts = new CancellationTokenSource();
                var token = _saveDebounceCts.Token;

                Task.Delay(500, token).ContinueWith(t =>
                {
                    if (t.IsCanceled) return;
                    SaveToFile(config);
                }, TaskScheduler.Default);
            }
        }

        private void SaveToFile(AppConfig config)
        {
            lock (_writeLock)
            {
                try
                {
                    string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
                    string tempPath = _configPath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, _configPath, true);
                }
                catch (Exception ex)
                {
                    // 写盘失败意味着用户刚改的设置重启后会丢，必须让他当场看到，而不是以为已经保存
                    _log.LogError($"[配置] 保存配置失败，本次修改重启后会丢失：{ex.Message}");
                }
            }
        }

    }
}
