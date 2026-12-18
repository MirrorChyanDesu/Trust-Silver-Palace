using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Windows.Forms;
using TrustSP.Helpers;
using TrustSP.Models;
using TrustSP.Views.Controls;
using System.IO;
using System.Threading.Tasks;

namespace TrustSP.ViewModels.Pages
{
    public partial class StartPageViewModel
    {
        public ObservableCollection<string> Logs { get; } = new();

        //     暴露给界面用于颜色绑定
        public AppConfig Config => _config;

        [ObservableProperty] private bool _isLogEnabled = true;
        [ObservableProperty] private string _logWindowBtnText = TranslationService.Instance["打开日志"];
        [ObservableProperty] private double _maskOpacity = 0.1;
        [ObservableProperty] private double _maskTextOpacity = 1.0;

        // ===== 遮罩日志级别过滤（纯并集：勾哪些显示哪些；默认只 Info）=====
        [ObservableProperty] private bool _maskLogInfo = true;
        [ObservableProperty] private bool _maskLogWarn;
        [ObservableProperty] private bool _maskLogError;
        [ObservableProperty] private bool _maskLogDebug;
        [ObservableProperty] private bool _maskLogTrace;
        [ObservableProperty] private bool _maskLogCapture;

        /// <summary>「全部」勾选状态：六个级别全勾时为 true。set 时一次性同步六个级别。</summary>
        public bool MaskLogAll
        {
            get => MaskLogInfo && MaskLogWarn && MaskLogError && MaskLogDebug && MaskLogTrace && MaskLogCapture;
            set
            {
                MaskLogInfo = MaskLogWarn = MaskLogError = MaskLogDebug = MaskLogTrace = MaskLogCapture = value;
                OnPropertyChanged();
            }
        }

        partial void OnMaskLogInfoChanged(bool value) => OnMaskLogLevelChanged();
        partial void OnMaskLogWarnChanged(bool value) => OnMaskLogLevelChanged();
        partial void OnMaskLogErrorChanged(bool value) => OnMaskLogLevelChanged();
        partial void OnMaskLogDebugChanged(bool value) => OnMaskLogLevelChanged();
        partial void OnMaskLogTraceChanged(bool value) => OnMaskLogLevelChanged();
        partial void OnMaskLogCaptureChanged(bool value) => OnMaskLogLevelChanged();

        /// <summary>任一级别勾选变化：刷新「全部」状态、持久化、实时通知遮罩过滤。</summary>
        private void OnMaskLogLevelChanged()
        {
            OnPropertyChanged(nameof(MaskLogAll));
            if (!_isInitializing) SaveCurrentConfig();
            ApplyMaskLogLevels();
        }

        /// <summary>把当前勾选的级别集合推给遮罩（开着立即生效，没开则由 WindowService 缓存）。</summary>
        private void ApplyMaskLogLevels()
        {
            var levels = new System.Collections.Generic.List<LogEntryLevel>();
            if (MaskLogDebug) levels.Add(LogEntryLevel.Debug);
            if (MaskLogInfo) levels.Add(LogEntryLevel.Info);
            if (MaskLogWarn) levels.Add(LogEntryLevel.Warn);
            if (MaskLogError) levels.Add(LogEntryLevel.Error);
            if (MaskLogTrace) levels.Add(LogEntryLevel.Trace);
            if (MaskLogCapture) levels.Add(LogEntryLevel.Capture);
            _windowService?.SetMaskAllowedLevels(levels);
        }

        public int MaskPositionIndex
        {
            get => _config.MaskPosition;
            set
            {
                if (_config.MaskPosition != value)
                {
                    _config.MaskPosition = value;
                    OnPropertyChanged();
                    SaveCurrentConfig();
                }
            }
        }

        partial void OnMaskOpacityChanged(double value)
        {
            if (!_isInitializing) SaveCurrentConfig(); //守卫
            _windowService?.SetOverlayBackgroundOpacity(value);
            _windowService?.SetHotkeyHintStyle(value, MaskTextOpacity);
        }

        partial void OnMaskTextOpacityChanged(double value)
        {
            if (!_isInitializing) SaveCurrentConfig(); //守卫
            _windowService?.SetOverlayTextOpacity(value);
            _windowService?.SetHotkeyHintStyle(MaskOpacity, value);
        }

        partial void OnIsLogEnabledChanged(bool value)
        {
            _logService.IsEnabled = value;
            if (!_isInitializing) SaveCurrentConfig();
        }

        private void OnLogColorChanged()
        {
            LogPalette.UpdateFromConfig(_config);
            SaveCurrentConfig();
            OnPropertyChanged(nameof(Config));
        }

        [RelayCommand]
        private void ResetLogColors()
        {
            LogPalette.ResetToDefault(_config);
            OnLogColorChanged();
        }

        [RelayCommand]
        private void OpenLogDirectory()
        {
            var logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            Directory.CreateDirectory(logDir);
            _shellService.OpenFolder(logDir);
        }

        /// <summary>清空确认弹窗正文：写清删除范围、清空后的后果，以及为什么需要谨慎。</summary>
        private const string ClearLogFilesWarning =
            "你确定清空日志文件吗？\n\n" +
            "将删除 Logs 目录下全部 Log_*.txt 日志文件（含今天正在写入的这一份），删除后不可恢复。\n\n" +
            "清空以后会怎么样：\n" +
            "· 历史运行记录、报错堆栈、抓包与诊断信息全部丢失；报障时「一键复制日志」也就没有可追溯的内容了。\n" +
            "· 内存中还没来得及落盘的日志会一并丢弃。\n" +
            "· 正在运行的任务、快捷键和日志遮罩都不受影响，程序不会重启；日志窗口当前显示的内容也会保留。\n" +
            "· 新日志会从一份空文件重新开始写，因此清空后只保留这次操作之后的记录。\n\n" +
            "理由：日志文件是排查异常和向开发者报障的唯一现场证据，删掉就找不回来了。" +
            "若只是想腾磁盘空间，建议用「打开日志目录」手动删旧文件；正在排查问题时，请先复制日志再清空。";

        [RelayCommand]
        private async Task ClearLogFiles()
        {
            string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            int count = 0;
            try { count = Directory.Exists(logDir) ? Directory.GetFiles(logDir, "Log_*.txt").Length : 0; }
            catch { }   // 目录读不到也照样弹确认，真正删除时再报错

            string message = (count > 0 ? $"当前共有 {count} 个日志文件。\n\n" : "") + ClearLogFilesWarning;
            if (!await _dialogService.ShowConfirmAsync("清空日志文件", message)) return;

            try
            {
                int deleted = _logService.ClearLogFiles();
                // 清空后留一条记录：既能确认操作已发生，也标出日志从何时重新开始
                _logService.Log($"[日志] 已清空 {deleted} 个日志文件，日志从空文件重新开始记录");
                await _dialogService.ShowInfoAsync("清空日志文件",
                    deleted > 0
                        ? $"已清空 {deleted} 个日志文件。\n\n新日志会从空文件重新开始记录，日志窗口当前显示的内容不受影响。"
                        : "日志目录里没有可清空的日志文件。");
            }
            catch (System.Exception ex)
            {
                _logService.LogError($"[日志] 清空日志文件失败：{ex.Message}");
                await _dialogService.ShowInfoAsync("清空日志文件失败",
                    $"有文件无法删除，可能正被其他程序占用：\n\n{ex.Message}");
            }
        }

        [RelayCommand]
        private void PickColor(string colorPropertyName)
        {
            using var dialog = new ColorDialog();
            dialog.FullOpen = true;

            try
            {
                var currentHex = GetColorPropertyValue(colorPropertyName);
                dialog.Color = System.Drawing.ColorTranslator.FromHtml(currentHex);
            }
            catch { }

            if (dialog.ShowDialog() == DialogResult.OK)
            {
                string hex = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
                SetColorPropertyValue(colorPropertyName, hex);
                OnLogColorChanged();
            }
        }

        private string GetColorPropertyValue(string propName)
        {
            var prop = _config.GetType().GetProperty(propName);
            return prop?.GetValue(_config)?.ToString() ?? "#FFFFFF";
        }

        private void SetColorPropertyValue(string propName, string hex)
        {
            var prop = _config.GetType().GetProperty(propName);
            prop?.SetValue(_config, hex);
        }
    }
}