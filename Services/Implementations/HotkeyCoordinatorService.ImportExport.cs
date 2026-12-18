using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Input;
using TrustSP.Models;

namespace TrustSP.Services.Implementations
{
    /// <summary>
    /// HotkeyCoordinatorService —— 快捷键 导入/导出/重置 部分。
    /// 备份目录：UserData\HotKeys\；默认文件名 HotKeys0.json ~ HotKeys999.json（导出取第一个未占用编号）。
    /// 格式 = Dictionary&lt;string, HotKeyConfigItem&gt;，与 AppConfig.HotKeySettings 完全同构 → 导出即快照，导入即还原。
    /// </summary>
    public partial class HotkeyCoordinatorService
    {
        /// <summary>备份目录名（位于 UserData 根下）。</summary>
        public const string HotKeysDirName = "HotKeys";

        /// <summary>备份目录完整路径：UserData\HotKeys\。</summary>
        public static string HotKeysDirectory => Path.Combine(FindUserDataRoot(), HotKeysDirName);

        /// <summary>默认导出路径：HotKeys0.json ~ HotKeys999.json 取第一个未占用的；全满时用时间戳兜底。同时确保目录存在。</summary>
        public string NextDefaultExportPath()
        {
            var dir = HotKeysDirectory;
            Directory.CreateDirectory(dir);
            for (int n = 0; n <= 999; n++)
            {
                var p = Path.Combine(dir, $"HotKeys{n}.json");
                if (!File.Exists(p)) return p;
            }
            return Path.Combine(dir, $"HotKeys_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        }

        /// <summary>导出全部快捷键到 JSON。path 传 null → 自动取 HotKeys{n}.json。返回实际写入路径。</summary>
        public string ExportHotKeys(string? path = null)
        {
            path ??= NextDefaultExportPath();
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, JsonSerializer.Serialize(Config.HotKeySettings, options));
            _logService.Log($"[快捷键] 已导出 {Config.HotKeySettings.Count} 条绑定 → {path}");
            return path;
        }

        /// <summary>
        /// 从 JSON 导入快捷键（替换语义：先清空现有全部绑定，再按文件逐条恢复）。
        /// 未知 ID 与垃圾键自动跳过；文件内同键冲突先到先得。返回 (应用条数, 跳过/清空条数)。
        /// </summary>
        public (int applied, int skipped) ImportHotKeys(string path)
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, HotKeyConfigItem>>(File.ReadAllText(path))
                       ?? new Dictionary<string, HotKeyConfigItem>();

            var byId = GetAllNonDirectoryHotkey(HotKeys).ToDictionary(m => m.ConfigPropertyName);
            int applied = 0, skipped = 0;

            _isInitializing = true; // 批量期间抑制逐条落盘/抢占弹窗/重注册，结束后统一处理
            try
            {
                // ① 替换语义：先清空现有全部绑定
                foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
                    m.HotKey = HotKey.None;

                // ② 按文件恢复
                foreach (var (id, item) in data)
                {
                    if (item == null || !byId.TryGetValue(id, out var m)) { skipped++; continue; }
                    var key = KeyInterop.KeyFromVirtualKey(item.Key);
                    if (key is Key.None or Key.System or Key.Tab or Key.ImeProcessed or Key.DeadCharProcessed) { skipped++; continue; }
                    m.HotKey = new HotKey { Key = key, Modifiers = (ModifierKeys)item.Modifiers };
                    if (Enum.TryParse<HotKeyTypeEnum>(item.HotKeyType, out var t) && (t != HotKeyTypeEnum.GlobalRegister || m.AllowGlobal))
                        m.HotKeyType = t;
                    applied++;
                }

                // ③ 同键去重（防手改文件）：先出现者保留，后到的清空
                var seen = new HashSet<string>();
                foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
                {
                    if (m.HotKey.Key == Key.None) continue;
                    string k = $"{(int)m.HotKey.Key}|{(int)m.HotKey.Modifiers}";
                    if (!seen.Add(k))
                    {
                        _logService.LogWarning($"[快捷键] 导入文件同键冲突，已清空：{m.FunctionName}");
                        m.HotKey = HotKey.None;
                        skipped++;
                    }
                }

                // ④ 全量写回配置（与 RestoreOne 同构）
                foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
                {
                    if (m.HotKey.Key == Key.None) Config.HotKeySettings.Remove(m.ConfigPropertyName);
                    else Config.HotKeySettings[m.ConfigPropertyName] = new HotKeyConfigItem
                    {
                        Id = m.ConfigPropertyName,
                        Key = KeyInterop.VirtualKeyFromKey(m.HotKey.Key),
                        Modifiers = (int)m.HotKey.Modifiers,
                        HotKeyType = m.HotKeyType.ToString()
                    };
                    _acceptedHotKeys[m.ConfigPropertyName] = m.HotKey;
                }
            }
            finally { _isInitializing = false; }

            ReRegisterAll();
            _configService.Save(Config);
            HotKeysChanged?.Invoke();
            _logService.Log($"[快捷键] 导入完成：应用 {applied} 条，跳过/清空 {skipped} 条 ← {path}");
            return (applied, skipped);
        }

        /// <summary>清空全部快捷键绑定（键位类型保留）。返回清空条数。</summary>
        public int ClearAllHotKeys()
        {
            int cleared = 0;
            _isInitializing = true;
            try
            {
                foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
                {
                    if (m.HotKey.Key == Key.None) continue;
                    m.HotKey = HotKey.None;
                    Config.HotKeySettings.Remove(m.ConfigPropertyName);
                    _acceptedHotKeys[m.ConfigPropertyName] = HotKey.None;
                    cleared++;
                }
            }
            finally { _isInitializing = false; }

            ReRegisterAll();
            _configService.Save(Config);
            HotKeysChanged?.Invoke();
            _logService.Log($"[快捷键] 已清空全部绑定（{cleared} 条）");
            return cleared;
        }

        /// <summary>
        /// 一键切换全部热键类型：GlobalRegister（全局热键）⇄ KeyboardMonitor（键鼠监听）。
        /// 目标由调用方传入；长按功能（AllowGlobal=false）锁死键鼠监听，跳过不切。
        /// 批量期间用 _isInitializing 抑制逐条落盘/重注册，结束后统一处理。
        /// 返回实际切换条数。
        /// </summary>
        public int SwitchAllHotKeyType(HotKeyTypeEnum target)
        {
            int changed = 0;
            _isInitializing = true;
            try
            {
                foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
                {
                    // 长按功能无全局资格，且它本来就是键鼠监听，跳过
                    if (!m.AllowGlobal) continue;
                    if (m.HotKeyType == target) continue;

                    m.HotKeyType = target;
                    changed++;

                    // 同步持久化字典：改类型不改变 Key/Modifiers，按现状写入或移除
                    if (m.HotKey.Key == Key.None) Config.HotKeySettings.Remove(m.ConfigPropertyName);
                    else Config.HotKeySettings[m.ConfigPropertyName] = new HotKeyConfigItem
                    {
                        Id = m.ConfigPropertyName,
                        Key = KeyInterop.VirtualKeyFromKey(m.HotKey.Key),
                        Modifiers = (int)m.HotKey.Modifiers,
                        HotKeyType = m.HotKeyType.ToString()
                    };
                }
            }
            finally { _isInitializing = false; }

            ReRegisterAll();
            _configService.Save(Config);
            _logService.Log($"[快捷键] 一键切换类型为 {target}（{changed} 条）");
            return changed;
        }

        /// <summary>当前是否存在任一「允许全局」的功能处于全局热键类型。用于一键按钮的显示状态判定。</summary>
        public bool HasAnyGlobalHotKey()
        {
            return GetAllNonDirectoryHotkey(HotKeys)
                .Any(m => m.AllowGlobal && m.HotKeyType == HotKeyTypeEnum.GlobalRegister);
        }

        /// <summary>全部重注册（导入/清空后统一调用：批量期间逐条重注册被 _isInitializing 跳过了）。</summary>
        private void ReRegisterAll()
        {
            foreach (var m in GetAllNonDirectoryHotkey(HotKeys))
            {
                m.UnRegisterHotKey(_hotKeyService);
                m.RegisterHotKey(_hotKeyService);
            }
        }

        /// <summary>定位 UserData 根目录（从 exe 向上查找，兼容 bin\Debug 与发布目录）。
        /// 若项目里已有公共的 UserData 定位方法，请换成同一个实现，保证全局只有一份 UserData。</summary>
        private static string FindUserDataRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "UserData");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent!;
            }
            string fallback = Path.Combine(AppContext.BaseDirectory, "UserData");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
