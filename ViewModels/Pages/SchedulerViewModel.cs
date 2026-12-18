using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.Views.Windows;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>任务行显示包装：POCO 模型 + 运行状态列。</summary>
    public partial class TaskRow : ObservableObject
    {
        public SchedulerTaskItem Item { get; }
        public string Name => Item.Name;
        public string Type => Item.Type;
        public int RunNum => Item.RunNum;
        public int RetryCount => Item.RetryCount; //   新增：重试列显示

        [ObservableProperty]
        private string _status = "待命";

        public TaskRow(SchedulerTaskItem item) { Item = item; }
    }

    public partial class SchedulerViewModel : ObservableObject
    {
        private readonly SchedulerService _runner;
        private readonly ILogService _log;
        private readonly IFileDialogService _fileDialogService;
        private readonly TaskLaneCoordinator _lane;
        private readonly IWindowService _windowService;

        public ObservableCollection<SchedulerGroupDoc> Groups { get; } = new();
        public ObservableCollection<TaskRow> TaskRows { get; } = new();
        public ObservableCollection<string> AvailableScripts { get; } = new();
        public ObservableCollection<string> AvailableMacros { get; } = new();

        [ObservableProperty]
        private SchedulerGroupDoc? _selectedGroup;
        [ObservableProperty]
        private string? _pickedScript;
        [ObservableProperty]
        private string? _pickedMacro;
        [ObservableProperty]
        private bool _isRunning;
        [ObservableProperty]
        private string _runStatusText = "空闲";

        public SchedulerViewModel(SchedulerService runner, ILogService log, IFileDialogService fileDialogService,
            TaskLaneCoordinator lane, IWindowService windowService)
        {
            _runner = runner;
            _log = log;
            _fileDialogService = fileDialogService;
            _lane = lane;
            _windowService = windowService;

            _runner.OnRunningChanged += running =>
            {
                IsRunning = running;
                RunStatusText = running ? "执行中…" : "空闲";
            };
            _runner.OnTaskStateChanged += (_, task, status) =>
            {
                var row = TaskRows.FirstOrDefault(r => r.Name == task);
                if (row != null) row.Status = status;
            };

            Reload();
            RefreshScripts();
            RefreshMacros();
        }

        partial void OnSelectedGroupChanged(SchedulerGroupDoc? value) => RebuildRows();

        private void RebuildRows()
        {
            TaskRows.Clear();
            if (SelectedGroup != null)
                foreach (var t in SelectedGroup.Tasks)
                    TaskRows.Add(new TaskRow(t));
        }

        /// <summary>改动落盘 + 刷表格的统一收口。</summary>
        private void CommitGroup()
        {
            if (SelectedGroup == null) return;
            SchedulerGroupService.Save(SelectedGroup);
            RebuildRows();
        }

        [RelayCommand]
        private void Reload()
        {
            Groups.Clear();
            foreach (var g in SchedulerGroupService.List(message => _log.LogWarning(message)))
                Groups.Add(g);
            SelectedGroup = Groups.FirstOrDefault();
        }

        /// <summary>重扫脚本目录（UserData\Scripts）。</summary>
        [RelayCommand]
        private void RefreshScripts()
        {
            AvailableScripts.Clear();
            Directory.CreateDirectory(SchedulerGroupService.ScriptsDir);
            foreach (var f in Directory.GetFiles(SchedulerGroupService.ScriptsDir, "*.js"))
                AvailableScripts.Add(Path.GetFileName(f));
        }

        [RelayCommand]
        private void AddGroup()
        {
            var n = 1;
            while (Groups.Any(g => g.Name == $"配置组{n}")) n++;
            var g = new SchedulerGroupDoc { Name = $"配置组{n}" };
            SchedulerGroupService.Save(g);
            Groups.Add(g);
            SelectedGroup = g;
        }

        [RelayCommand]
        private void DeleteGroup(SchedulerGroupDoc? g)
        {
            if (g == null || IsRunning) return;
            SchedulerGroupService.Delete(g.Name);
            Groups.Remove(g);
            SelectedGroup = Groups.FirstOrDefault();
        }

        /// <summary>重命名分组（双击触发，代码后置会传 SelectedGroup）。</summary>
        [RelayCommand]
        private void RenameGroup(SchedulerGroupDoc? g)
        {
            if (g == null || IsRunning) return;
            var newName = RenameDialog.Show("重命名分组", g.Name);
            if (string.IsNullOrWhiteSpace(newName) || newName == g.Name) return;
            if (Groups.Any(x => x.Name == newName))
            {
                _log.LogWarning($"[调度器] 分组名「{newName}」已存在");
                return;
            }
            SchedulerGroupService.Delete(g.Name);
            g.Name = newName;
            SchedulerGroupService.Save(g);
            var idx = Groups.IndexOf(g);
            Groups.RemoveAt(idx);
            Groups.Insert(idx, g);
            SelectedGroup = g;
        }

        /// <summary>重扫宏目录（Data\Macros）。</summary>
        [RelayCommand]
        private void RefreshMacros()
        {
            AvailableMacros.Clear();
            if (!Directory.Exists(SchedulerGroupService.MacrosDir)) return;
            foreach (var f in Directory.GetFiles(SchedulerGroupService.MacrosDir, "*.json"))
                AvailableMacros.Add(Path.GetFileName(f));
        }

        /// <summary>「刷新页面」按钮：同时重扫脚本目录与宏目录（原来只刷脚本，宏列表停在构造时的一次快照）。</summary>
        [RelayCommand]
        private void RefreshPage()
        {
            RefreshScripts();
            RefreshMacros();
        }

        /// <summary>从磁盘选择宏文件并复制到 Data\Macros，确保调度器总能按文件名找到它。</summary>
        [RelayCommand]
        private void PickMacroFile()
        {
            var path = _fileDialogService.PickOpenFile("宏文件 (*.json)|*.json", SchedulerGroupService.MacrosDir);
            if (path == null) return;
            var fileName = Path.GetFileName(path);
            var dir = SchedulerGroupService.MacrosDir;
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, fileName);
            if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(path, target, overwrite: true); }
                catch (Exception ex)
                {
                    _log.LogError($"[调度器] 复制宏文件失败: {ex.Message}");
                    return;
                }
            }
            PickedMacro = fileName;
            if (!AvailableMacros.Contains(fileName)) AvailableMacros.Add(fileName);
        }

        [RelayCommand]
        private void AddMacroTask()
        {
            if (SelectedGroup == null || string.IsNullOrWhiteSpace(PickedMacro)) return;
            SelectedGroup.Tasks.Add(new SchedulerTaskItem
            {
                Name = Path.GetFileNameWithoutExtension(PickedMacro),
                Type = "KeyMouse",
                Target = PickedMacro
            });
            CommitGroup();
            _log.LogInfo($"[调度器] 已添加键鼠宏任务: {PickedMacro}");
        }

        [RelayCommand]
        private void AddScriptTask()
        {
            if (SelectedGroup == null || PickedScript == null) return;
            SelectedGroup.Tasks.Add(new SchedulerTaskItem
            {
                Name = Path.GetFileNameWithoutExtension(PickedScript),
                Type = "JsScript",
                Target = PickedScript
            });
            CommitGroup();
        }

        [RelayCommand]
        private void RemoveTask(TaskRow? row)
        {
            if (SelectedGroup == null || row == null) return;
            SelectedGroup.Tasks.Remove(row.Item);
            CommitGroup();
        }

        /// <summary>编辑任务（名称/次数/超时/重试/启用）。</summary>
        [RelayCommand]
        private void EditTask(TaskRow? row)
        {
            if (SelectedGroup == null || row == null || IsRunning) return;
            var edited = TaskEditDialog.Show(row.Item);
            if (edited == null) return; // 取消
            var idx = SelectedGroup.Tasks.IndexOf(row.Item);
            if (idx < 0) { RebuildRows(); return; }
            SelectedGroup.Tasks[idx] = edited;
            CommitGroup();
            _log.LogInfo($"[调度器] 已编辑任务「{edited.Name}」（次数={edited.RunNum}，超时={edited.TimeoutSeconds}s，重试={edited.RetryCount}次/{edited.RetryDelayMs}ms，启用={edited.Enabled}）");
        }

        /// <summary>上移任务（零依赖排序；后续可升级拖拽）。</summary>
        [RelayCommand]
        private void MoveTaskUp(TaskRow? row)
        {
            if (SelectedGroup == null || row == null || IsRunning) return;
            var idx = SelectedGroup.Tasks.IndexOf(row.Item);
            if (idx <= 0) return;
            SelectedGroup.Tasks.RemoveAt(idx);
            SelectedGroup.Tasks.Insert(idx - 1, row.Item);
            CommitGroup();
            _log.LogDebug($"[调度器] 任务「{row.Name}」上移至第 {idx} 位");
        }

        /// <summary>下移任务。</summary>
        [RelayCommand]
        private void MoveTaskDown(TaskRow? row)
        {
            if (SelectedGroup == null || row == null || IsRunning) return;
            var idx = SelectedGroup.Tasks.IndexOf(row.Item);
            if (idx < 0 || idx >= SelectedGroup.Tasks.Count - 1) return;
            SelectedGroup.Tasks.RemoveAt(idx);
            SelectedGroup.Tasks.Insert(idx + 1, row.Item);
            CommitGroup();
            _log.LogDebug($"[调度器] 任务「{row.Name}」下移至第 {idx + 2} 位");
        }

        /// <summary>导出当前配置组为 JSON（分享给别人）。</summary>
        [RelayCommand]
        private void ExportGroup()
        {
            if (SelectedGroup == null) return;
            var path = _fileDialogService.PickSaveFile("调度配置组 (*.json)|*.json",
                SanitizeFile(SelectedGroup.Name) + ".json", SchedulerGroupService.Dir);
            if (path == null) return;
            try
            {
                var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                File.WriteAllText(path, JsonSerializer.Serialize(SelectedGroup, opts));
                _log.LogInfo($"[调度器] 已导出配置组「{SelectedGroup.Name}」（{SelectedGroup.Tasks.Count} 个任务）");
            }
            catch (Exception ex)
            {
                _log.LogError($"[调度器] 导出失败: {ex.Message}");
            }
        }

        /// <summary>导入配置组 JSON：校验 schema → 重名处理 → 落盘并选中。</summary>
        [RelayCommand]
        private void ImportGroup()
        {
            var path = _fileDialogService.PickOpenFile("调度配置组 (*.json)|*.json", SchedulerGroupService.Dir);
            if (path == null) return;

            SchedulerGroupDoc? doc;
            try
            {
                doc = JsonSerializer.Deserialize<SchedulerGroupDoc>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                _log.LogError($"[调度器] 导入失败，JSON 解析错误: {ex.Message}");
                return;
            }

            if (doc is not { Schema: 1 } || string.IsNullOrWhiteSpace(doc.Name))
            {
                _log.LogWarning("[调度器] 导入失败：schema 校验不通过或组名为空");
                return;
            }
            doc.Name = doc.Name.Trim();

            if (Groups.Any(g => g.Name == doc.Name))
            {
                var newName = RenameDialog.Show("导入的组名已存在，请输入新组名", doc.Name);
                if (string.IsNullOrWhiteSpace(newName)) return;
                doc.Name = newName.Trim();
                if (Groups.Any(g => g.Name == doc.Name))
                {
                    _log.LogWarning($"[调度器] 导入失败：组名「{doc.Name}」仍与现有组重名");
                    return;
                }
            }

            SchedulerGroupService.Save(doc);
            Groups.Add(doc);
            SelectedGroup = doc;
            _log.LogInfo($"[调度器] 已导入配置组: {doc.Name}（{doc.Tasks.Count} 个任务）");
        }

        private static string SanitizeFile(string name)
        {
            var clean = new string(name.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray()).Trim();
            return string.IsNullOrEmpty(clean) ? "未命名分组" : clean;
        }

        [RelayCommand]
        private async Task RunGroupAsync()
        {
            if (SelectedGroup == null || IsRunning) return;
            if (!EngineGuard.EnsureReady()) return; // 引擎守卫

            // 启动前清场（"优先启动为准"，与录制页对齐）
            try
            {
                await _lane.PreemptForUserTaskAsync();
                _log.LogInfo("[调度器] 启动前清场完成");
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[调度器] 启动前清场失败（忽略继续）: {ex.Message}");
            }

            try
            {
                await _runner.RunGroupAsync(SelectedGroup.Name, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogError($"[调度] 执行失败: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task RunAllAsync()
        {
            if (IsRunning || Groups.Count == 0) return;
            if (!EngineGuard.EnsureReady()) return; // 引擎守卫

            try
            {
                await _lane.PreemptForUserTaskAsync();
                _log.LogInfo("[调度器] 连续执行前清场完成");
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[调度器] 连续执行前清场失败（忽略继续）: {ex.Message}");
            }

            try
            {
                await _runner.RunGroupsAsync(Groups.Select(g => g.Name), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log.LogError($"[调度] 连续执行失败: {ex.Message}");
            }
        }

        [RelayCommand]
        private void Stop() => _runner.Stop();

        [RelayCommand]
        private void SkipCurrent() => _runner.SkipCurrent();

        /// <summary>打开调度器文档（Assets\Docs）。</summary>
        [RelayCommand]
        private void OpenDoc()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "SchedulerUsageGuide.md");
            var md = File.Exists(path) ? File.ReadAllText(path) : "# 文档缺失\r\n" + path;
            _windowService.ShowDocViewer("调度器使用指南", md);
        }
    }
}
