using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using TrustSP.Helpers.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Scripting;

namespace TrustSP.ViewModels.Pages
{
    public partial class JsScriptViewModel : ObservableObject
    {
        /// <summary>脚本目录（与 SchedulerGroupService.ScriptsDir / ScriptEngineService 同路径）。</summary>
        public static string ScriptsDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "Scripts");

        private readonly ScriptEngineService _jsEngine;
        private readonly ILogService _log;
        private readonly IDispatcherService _dispatcherService;

        public ObservableCollection<string> Files { get; } = new();

        [ObservableProperty] private string? _selectedFile;
        [ObservableProperty] private string _editorText = "";
        [ObservableProperty] private string _consoleText = "";
        [ObservableProperty] private string _title = "未选择文件";
        [ObservableProperty] private bool _isScriptRunning;   //    运行状态：驱动停止按钮亮/灰

        public JsScriptViewModel(ScriptEngineService jsEngine, ILogService log, IDispatcherService dispatcherService)
        {
            _jsEngine = jsEngine;
            _log = log;
            _dispatcherService = dispatcherService;
            _jsEngine.OnJsLog += (level, msg) => Append($"[{DateTime.Now:HH:mm:ss}] [{level}] {msg}");
            Refresh();
        }

        partial void OnSelectedFileChanged(string? value)
        {
            if (value == null) { Title = "未选择文件"; return; }
            try
            {
                EditorText = File.ReadAllText(Path.Combine(ScriptsDir, value));
                Title = value;
            }
            catch (Exception ex) { Append($"[error] 读取失败: {ex.Message}"); }
        }

        private void Append(string line)
        {
            void Apply() => ConsoleText += line + Environment.NewLine;
            // 已在界面线程就直接写，避免日志多时每行都排一次队；否则异步投递，不阻塞脚本线程
            if (_dispatcherService.CheckAccess()) Apply(); else _dispatcherService.BeginInvoke(Apply);
        }

        [RelayCommand]
        private void Refresh()
        {
            Directory.CreateDirectory(ScriptsDir);
            var sel = SelectedFile;
            Files.Clear();
            foreach (var f in Directory.GetFiles(ScriptsDir, "*.js"))
                Files.Add(Path.GetFileName(f));
            SelectedFile = sel != null && Files.Contains(sel) ? sel : Files.FirstOrDefault();
        }

        [RelayCommand]
        private void NewFile()
        {
            if (IsScriptRunning) { Append("[error] 运行中，先停止"); return; }
            var n = 1;
            while (Files.Contains($"script{n}.js")) n++;
            var name = $"script{n}.js";
            File.WriteAllText(Path.Combine(ScriptsDir, name),
                "// 在这里编写 JS 脚本\r\n// 可用: log.info/error/debug, automation.Press/Click/PressQ/Attack/SwitchNext, sleep\r\n// 支持顶层 await 与顶层 return\r\n");
            Refresh();
            SelectedFile = name;
        }

        [RelayCommand]
        private void Save()
        {
            if (SelectedFile == null) { Append("[error] 未选择文件"); return; }
            if (IsScriptRunning) { Append("[error] 运行中，先停止再保存"); return; }
            if (!_jsEngine.TryCompile(EditorText, out var err))
            {
                Append($"[error] 语法错误，未保存: {err}");
                return;
            }
            File.WriteAllText(Path.Combine(ScriptsDir, SelectedFile), EditorText);
            Title = SelectedFile;
            Append($"[{DateTime.Now:HH:mm:ss}] [info] 已保存 {SelectedFile}");
        }

        [RelayCommand]
        private async Task RunAsync()
        {
            if (SelectedFile == null) { Append("[error] 未选择文件"); return; }
            if (IsScriptRunning) { Append("[warn] 已有脚本在跑，先点 ⏹ 停止"); return; }
            if (!EngineGuard.EnsureReady()) return;

            File.WriteAllText(Path.Combine(ScriptsDir, SelectedFile), EditorText);   // 跑的就是看到的内容
            Append($"[{DateTime.Now:HH:mm:ss}] ▶ 运行 {SelectedFile} ──");
            IsScriptRunning = true;
            try
            {
                var result = await _jsEngine.ExecuteScriptAsync(EditorText, 0, CancellationToken.None);
                switch (result.Finish)
                {
                    case ScriptFinish.Stopped:
                        Append($"[{DateTime.Now:HH:mm:ss}] ⏹ 已停止（后台脚本可能仍在运行）"); break;
                    case ScriptFinish.TimedOut:
                        Append($"[{DateTime.Now:HH:mm:ss}] ⏱ 执行超时"); break;
                    case ScriptFinish.Error:
                        Append($"[{DateTime.Now:HH:mm:ss}] ❌ {result.Error}"); break;
                    default:
                        Append($"[{DateTime.Now:HH:mm:ss}] ✅ 完成 | 返回: {result.Output}"); break;
                }
            }
            catch (Exception ex) { Append($"[{DateTime.Now:HH:mm:ss}] ❌ {ex.Message}"); }
            finally { IsScriptRunning = false; }
        }
        [RelayCommand]
        private void OpenApiDoc() => ApiDoc.OpenViewer();


        /// <summary>   停止当前脚本（立即返回，脚本在后台被中断）。</summary>
        [RelayCommand]
        private void Stop()
        {
            _jsEngine.StopScript();
            Append($"[{DateTime.Now:HH:mm:ss}] ⏹ 停止指令已发送");
        }

        [RelayCommand]
        private void OpenFolder()
        {
            Directory.CreateDirectory(ScriptsDir);
            Process.Start(new ProcessStartInfo { FileName = ScriptsDir, UseShellExecute = true });
        }

        /// <summary>点击 AI 模型格子 → 弹出详情/操作窗口。</summary>
        [RelayCommand]
        private async Task OpenAi(AiInfo ai) => await AiMod.ShowAsync(ai);
    }
}