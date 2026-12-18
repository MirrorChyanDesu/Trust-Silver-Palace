using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using TrustSP.Models;
using TrustSP.Models.Macro;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Macro;
using TrustSP.Services.Scripting;

namespace TrustSP.Services
{
    /// <summary>
    /// 配置组读写（同步原子写）。本文件含两个类：SchedulerGroupService（存储）+ SchedulerService（执行引擎）。
    ///    脚本目录已迁移到 UserData\Scripts（与 JsScriptViewModel / ScriptEngineService 三处同路径）。
    /// </summary>
    public static class SchedulerGroupService
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Dir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "Scheduler");

        /// <summary>   脚本目录（UserData\Scripts）。</summary>
        public static string ScriptsDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "Scripts");

        /// <summary>键鼠宏目录（Data\Macros），与录制页共用。</summary>
        public static string MacrosDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "Macros");

        /// <param name="onSkipped">
        /// 有分组文件读不出来时回调文件名与原因。读不出来的文件会被改名备份并跳过，
        /// 不回调的话用户只会看到自己的调度组“凭空消失”，却不知道为什么、也不知道怎么找回。
        /// </param>
        public static IReadOnlyList<SchedulerGroupDoc> List(Action<string>? onSkipped = null) =>
            Directory.Exists(Dir)
                ? Directory.GetFiles(Dir, "*.json")
                    .Select(p => LoadFromFile(p, onSkipped)).Where(d => d != null).Cast<SchedulerGroupDoc>()
                    .OrderBy(d => d.Name).ToList()
                : new List<SchedulerGroupDoc>();

        private static SchedulerGroupDoc? LoadFromFile(string path, Action<string>? onSkipped = null)
        {
            try
            {
                var doc = JsonSerializer.Deserialize<SchedulerGroupDoc>(File.ReadAllText(path));
                if (doc is { Schema: 1 }) return doc;
                BackupAndReport(path, "版本号不是当前支持的 1", onSkipped);
                return null;
            }
            catch (Exception ex)
            {
                BackupAndReport(path, ex.Message, onSkipped);
                return null;
            }
        }

        // 备份失败本身不能再抛：枚举分组是启动路径，一个坏文件不能连累其它分组都加载不出来
        private static void BackupAndReport(string path, string reason, Action<string>? onSkipped)
        {
            string? backupPath = null;
            try { backupPath = path + ".corrupt"; File.Move(path, backupPath, true); }
            catch { backupPath = null; }
            onSkipped?.Invoke($"调度组文件「{Path.GetFileName(path)}」无法读取（{reason}），已跳过。原文件备份在：{(backupPath != null ? Path.GetFileName(backupPath) : "原位置（备份失败）")}");
        }

        public static void Save(SchedulerGroupDoc doc)
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, Sanitize(doc.Name) + ".json");
            var tmp = path + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, JsonOpts));
            File.Move(tmp, path, overwrite: true);
            try { File.Delete(tmp); } catch { }
        }

        public static void Delete(string name)
        {
            var p = Path.Combine(Dir, Sanitize(name) + ".json");
            if (File.Exists(p)) File.Delete(p);
        }

        private static string Sanitize(string name)
        {
            var clean = new string(name.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray()).Trim();
            return string.IsNullOrEmpty(clean) ? "未命名分组" : clean;
        }
    }

    /// <summary>
    /// 调度执行引擎（公开 API）。组/任务双层取消（Stop 全停 / SkipCurrent 跳过当前）、
    /// 并发守卫、Shell 进程树清理、按任务超时、状态事件。
    /// </summary>
    public sealed class SchedulerService
    {
        private static readonly JsonSerializerOptions MacroJsonOpts = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly ScriptEngineService _jsEngine;
        private readonly ILogService _log;
        private readonly AutomationService _automation;
        private readonly MacroPlayer _macroPlayer;
        private readonly SemaphoreSlim _runnerLock = new(1, 1);
        private readonly object _sync = new();
        private CancellationTokenSource? _groupCts;
        private CancellationTokenSource? _currentTaskCts;
        private Process? _currentProcess;
        private volatile bool _running;

        public bool IsRunning => _running;

        /// <summary>(组名, 任务名, 状态文本)。</summary>
        public event Action<string, string, string>? OnTaskStateChanged;
        /// <summary>执行状态变化（true 开始 / false 结束）。</summary>
        public event Action<bool>? OnRunningChanged;

        public SchedulerService(ScriptEngineService jsEngine, ILogService log,
            AutomationService automation, MacroPlayer macroPlayer)
        {
            _jsEngine = jsEngine;
            _log = log;
            _automation = automation;
            _macroPlayer = macroPlayer;
        }

        /// <summary>执行单个配置组（组内按顺序、按 RunNum 循环）。</summary>
        public async Task RunGroupAsync(string groupName, CancellationToken external)
        {
            if (!await _runnerLock.WaitAsync(0))
            {
                _log.LogWarning("[调度器] 已有分组正在执行中，请先停止当前任务");
                return;
            }
            _running = true;
            using var groupCts = CancellationTokenSource.CreateLinkedTokenSource(external);
            lock (_sync) _groupCts = groupCts;
            SafeInvoke(OnRunningChanged, true);
            try
            {
                var group = SchedulerGroupService.List().FirstOrDefault(g => g.Name == groupName)
                    ?? throw new InvalidOperationException($"配置组「{groupName}」不存在");
                _log.LogInfo($"[调度器] 开始执行分组: {group.Name}");
                await RunTasksAsync(group, groupCts.Token);
            }
            finally
            {
                lock (_sync) { _currentTaskCts = null; _groupCts = null; }
                _running = false;
                SafeInvoke(OnRunningChanged, false);
                _runnerLock.Release();
            }
        }

        /// <summary>连续执行多个配置组（组间 1s 缓冲）。</summary>
        public async Task RunGroupsAsync(IEnumerable<string> groupNames, CancellationToken external)
        {
            foreach (var name in groupNames.ToList())
            {
                if (external.IsCancellationRequested) break;
                await RunGroupAsync(name, external);
                try { await Task.Delay(1000, external); } catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>调度任务结果：用状态替代异常做控制流，停止/跳过/超时都不 throw（零调试器红字）。</summary>
        private enum TaskOutcome { Completed, Stopped, Skipped, TimedOut, Failed }

        /// <summary>可取消等待，被取消时返回 true 而不抛异常（避免调试器"引发的异常"通知）。</summary>
        private static async Task<bool> DelayOrCancelledAsync(int ms, CancellationToken ct)
        {
            long deadline = Environment.TickCount64 + Math.Max(0, ms);
            while (Environment.TickCount64 < deadline)
            {
                if (ct.IsCancellationRequested) return true;
                await Task.Delay((int)Math.Min(50, Math.Max(0, deadline - Environment.TickCount64)));
            }
            return ct.IsCancellationRequested;
        }

        private async Task RunTasksAsync(SchedulerGroupDoc group, CancellationToken groupToken)
        {
            foreach (var t in group.Tasks.ToList())
            {
                if (groupToken.IsCancellationRequested) break;
                if (!t.Enabled)
                {
                    _log.LogInfo($"[{group.Name}] {t.Name} 已禁用，跳过");
                    continue;
                }

                for (int i = 0; i < Math.Max(1, t.RunNum); i++)
                {
                    if (groupToken.IsCancellationRequested) break;

                    using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(groupToken);
                    lock (_sync) _currentTaskCts = taskCts;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        Notify(group.Name, t.Name, $"执行中 {i + 1}/{Math.Max(1, t.RunNum)}");
                        _log.LogInfo($"[{group.Name}] ▶ {t.Name}（第{i + 1}/{Math.Max(1, t.RunNum)}次）");

                        // 失败重试：RetryCount = 失败后的额外尝试次数（0 = 不重试）。
                        // 停止/跳过不重试；超时与普通异常在未耗尽重试次数时重试。
                        var maxAttempt = Math.Max(0, t.RetryCount);
                        var outcome = TaskOutcome.Completed;
                        string? error = null;
                        for (int attempt = 0; ; attempt++)
                        {
                            if (attempt > 0)
                            {
                                if (await DelayOrCancelledAsync(Math.Max(0, t.RetryDelayMs), taskCts.Token))
                                { outcome = TaskOutcome.Stopped; break; }
                                if (taskCts.IsCancellationRequested) { outcome = TaskOutcome.Stopped; break; }
                                Notify(group.Name, t.Name, $"失败重试 {attempt}/{maxAttempt}");
                                _log.LogWarning($"[{group.Name}] {t.Name} 第{i + 1}次执行失败，{t.RetryDelayMs}ms 后重试（{attempt}/{maxAttempt}）");
                            }

                            (outcome, error) = await RunTaskAsync(t, i + 1, group.Name, taskCts.Token);
                            if (outcome == TaskOutcome.Completed) break;
                            if (outcome is TaskOutcome.Stopped or TaskOutcome.Skipped) break;   // 停止不重试
                            if (attempt >= maxAttempt) break;                                   // 重试耗尽
                            _log.LogDebug($"[{group.Name}] {t.Name} 第 {attempt + 1} 次尝试失败（将重试）: {error}");
                        }

                        switch (outcome)
                        {
                            case TaskOutcome.Stopped:
                            case TaskOutcome.Skipped:
                                bool skip = taskCts.IsCancellationRequested && !groupToken.IsCancellationRequested;
                                Notify(group.Name, t.Name, skip ? "已跳过" : "已停止");
                                break;
                            case TaskOutcome.TimedOut:
                                Notify(group.Name, t.Name, "执行超时");
                                _log.LogWarning($"[{group.Name}] {t.Name} 超时（{t.TimeoutSeconds}s）");
                                break;
                            case TaskOutcome.Failed:
                                Notify(group.Name, t.Name, "执行失败");
                                _log.LogError($"[{group.Name}] ✘ {t.Name} 异常: {error}");
                                break;
                            default:
                                Notify(group.Name, t.Name, $"完成 {sw.Elapsed.TotalSeconds:F0}s");
                                _log.LogInfo($"[{group.Name}] ✔ {t.Name} 完成，耗时 {sw.Elapsed.TotalSeconds:F1}s");
                                break;
                        }
                        if (outcome != TaskOutcome.Completed) break;   // 非成功 → 不再跑该任务的剩余次数
                    }
                    finally
                    {
                        lock (_sync) _currentTaskCts = null;
                    }
                }
            }
        }

        private async Task<(TaskOutcome outcome, string? error)> RunTaskAsync(SchedulerTaskItem t, int iteration, string groupName, CancellationToken ct)
        {
            switch (t.Type)
            {
                case "JsScript":
                    var path = Path.Combine(SchedulerGroupService.ScriptsDir, t.Target);
                    if (!File.Exists(path)) return (TaskOutcome.Failed, $"脚本不存在: {t.Target}");
                    string code;
                    try { code = File.ReadAllText(path); }                 // 同步读，取消不抛
                    catch (Exception ex) { return (TaskOutcome.Failed, ex.Message); }
                    if (ct.IsCancellationRequested) return (TaskOutcome.Stopped, null);
                    var timeoutMs = t.TimeoutSeconds > 0 ? t.TimeoutSeconds * 1000 : 0;
                    _log.LogDebug($"[{groupName}] {t.Name} 执行脚本 | iteration={iteration} | 超时={timeoutMs}ms");

                    var r = await _jsEngine.ExecuteScriptAsync(code, timeoutMs, ct, iteration, groupName);
                    var outcome = r.Finish switch
                    {
                        ScriptFinish.Stopped => TaskOutcome.Stopped,
                        ScriptFinish.TimedOut => TaskOutcome.TimedOut,
                        ScriptFinish.Error => TaskOutcome.Failed,
                        _ => TaskOutcome.Completed
                    };
                    return (outcome, r.Error);

                case "Shell":
                    try { await ExecuteShellAsync(t, ct); return (TaskOutcome.Completed, null); }
                    catch (OperationCanceledException) { return (TaskOutcome.Stopped, null); }
                    catch (TimeoutException) { return (TaskOutcome.TimedOut, null); }
                    catch (Exception ex) { return (TaskOutcome.Failed, ex.Message); }

                case "KeyMouse":
                    try { await ExecuteMacroAsync(t, ct); return (TaskOutcome.Completed, null); }
                    catch (OperationCanceledException) { return (TaskOutcome.Stopped, null); }
                    catch (TimeoutException) { return (TaskOutcome.TimedOut, null); }
                    catch (Exception ex) { return (TaskOutcome.Failed, ex.Message); }

                default:
                    _log.LogWarning($"未知任务类型 {t.Type}，跳过");
                    return (TaskOutcome.Completed, null);
            }
        }

        /// <summary>回放 Data\Macros 下的键鼠宏；Target 只接受文件名，防止路径穿越。</summary>
        private async Task ExecuteMacroAsync(SchedulerTaskItem t, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(t.Target))
                throw new InvalidOperationException("键鼠宏任务未指定宏文件");
            var fileName = Path.GetFileName(t.Target);
            if (!string.Equals(fileName, t.Target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"宏路径只允许文件名，不接受目录: {t.Target}");

            var path = Path.Combine(SchedulerGroupService.MacrosDir, fileName);
            if (!File.Exists(path)) throw new FileNotFoundException($"宏文件不存在: {t.Target}");

            var macro = JsonSerializer.Deserialize<MacroFile>(await File.ReadAllTextAsync(path, ct), MacroJsonOpts)
                ?? throw new InvalidOperationException($"宏文件解析失败: {t.Target}");
            if (macro.MacroEvents == null || macro.MacroEvents.Count == 0)
                throw new InvalidOperationException($"宏文件没有事件: {t.Target}");

            var hwnd = _automation.CurrentHwnd;
            if (hwnd == IntPtr.Zero || !_automation.TryGetClientRegion(out _, out _, out var w, out var h, out _))
                throw new InvalidOperationException("未绑定游戏窗口或截图引擎未就绪，无法回放键鼠宏");

            CancellationTokenSource? timeoutCts = null;
            try
            {
                if (t.TimeoutSeconds > 0)
                {
                    timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(t.TimeoutSeconds));
                }
                await _macroPlayer.PlayAsync(macro, hwnd, w, h, timeoutCts?.Token ?? ct);
            }
            catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"键鼠宏回放超过 {t.TimeoutSeconds} 秒");
            }
            finally { timeoutCts?.Dispose(); }
        }

        private async Task ExecuteShellAsync(SchedulerTaskItem t, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {t.Target}",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.LogInfo($"[Shell 输出] {e.Data}"); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.LogError($"[Shell 错误] {e.Data}"); };
            if (!process.Start()) throw new InvalidOperationException("Shell 进程启动失败");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            lock (_sync) _currentProcess = process;
            try { await process.WaitForExitAsync(ct); }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                lock (_sync) { if (_currentProcess == process) _currentProcess = null; }
            }
        }

        /// <summary>停止整个分组执行（当前任务一并取消）。</summary>
        public void Stop()
        {
            CancellationTokenSource? cts; lock (_sync) cts = _groupCts;
            try { cts?.Cancel(); } catch { }
            try { _jsEngine.StopScript(); } catch { }
            try { _macroPlayer.Stop(); } catch { }
            KillCurrentProcess();
        }

        /// <summary>只跳过当前任务，组内后续任务继续。</summary>
        public void SkipCurrent()
        {
            CancellationTokenSource? cts; lock (_sync) cts = _currentTaskCts;
            try { cts?.Cancel(); } catch { }
            try { _jsEngine.StopScript(); } catch { }
            try { _macroPlayer.Stop(); } catch { }
            KillCurrentProcess();
        }

        private void KillCurrentProcess()
        {
            Process? p; lock (_sync) p = _currentProcess;
            try { p?.Kill(entireProcessTree: true); } catch { }
        }

        private void Notify(string group, string task, string status)
        { try { OnTaskStateChanged?.Invoke(group, task, status); } catch (Exception ex) { _log.LogError($"[调度器] 事件广播异常: {ex.Message}"); } }

        private void SafeInvoke(Action<bool>? e, bool v)
        { try { e?.Invoke(v); } catch (Exception ex) { _log.LogError($"[调度器] 事件广播异常: {ex.Message}"); } }
    }
}