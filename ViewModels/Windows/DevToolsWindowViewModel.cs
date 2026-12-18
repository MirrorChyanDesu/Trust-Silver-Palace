using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using System.IO;
using TrustSP.Helpers;
using TrustSP.Models.Toolkit;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Toolkit;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 开发者工具箱 VM —— 核心部分：全部字段/属性、构造函数、配置变更响应、取色表持久化。
    /// 按职责拆在 partial 文件（同一个类，零逻辑差异）：
    /// DevToolsWindowViewModel.Preview.cs —— 预览循环 / 窗口生命周期 / 编辑器截图按钮挂钩
    /// DevToolsWindowViewModel.Frame.cs   —— 帧管线 GrabOneFrame / 放大镜 / 取色点击
    /// DevToolsWindowViewModel.Capture.cs —— 截图 / 自动保存 / 送编辑器 / 框选命令
    /// 注意：所有 private 字段统一声明在本文件，其他 partial 只放方法。
    /// </summary>
    public partial class DevToolsWindowViewModel : ObservableObject
    {
        private const int PickSlots = 10;
        private const int MagSrcPx = 25;
        private const int MagDispPx = 170;
        private const int MinIntervalMs = 50;
        private const int MaxIntervalMs = 2000;
        private const int DefaultIntervalMs = 500;
        private readonly IGameService _game;
        private readonly IClipboardService _clipboard;
        private readonly IFileDialogService _fileDialogs;
        private readonly ILogService _log;
        private readonly IConfigService _configService;
        private readonly NteRenderContextManager _render;
        private readonly MagnifierService _magnifier;
        private readonly ImageEditorWindowService _editorWindows;
        private readonly DevToolsConfig _cfg;
        private readonly IShellService _shell;
        private Mat? _frame;
        private Mat? _regionBase;
        private bool _freezeRestore;
        private DateTime _lastMagUpdate = DateTime.MinValue;
        private readonly DispatcherTimer _saveDebounce;
        private int _isSaving; // 自动保存连拍防重入：0=空闲 1=进行中
        private const int PauseReasonAutoSave = 1; // 预览挂起原因位:自动保存连拍中
        private const int PauseReasonEditorOpen = 2; // 预览挂起原因位:图像编辑器打开中
        private int _pauseLiveReason; // 位标志:多来源挂起预览(全部读写走 Volatile.*,不再加 volatile 修饰以消除 CS0420)
        private int _liveGeneration; // 预览循环代际:每次启停自增,过期循环自行退出(防快速改间隔叠加多循环)
        private CancellationTokenSource? _liveCts;
        private Mat? _lastCapture; // 最近一次截图的图（编辑按钮优先打开它；没有任何截图时才抓最新帧）
        private readonly object _lastCaptureLock = new();
        private readonly object _wbGate = new(); // _wbCache 写入/替换与 UI 线程换缓冲互斥
        private readonly object _bgraLock = new(); // _bgraMat 转换互斥(预览线程/手动取帧共享)
        private WriteableBitmap? _wbCache; // UI 线程侧:已交给 Image 的位图(尺寸不变时复用)
        private Mat? _bgraMat; // BGR→BGRA 转换目标,跨帧复用,不再每帧 new 8MB Mat
        private Mat? _magMat; // 放大镜取样块(25×25),跨帧复用
        private Mat? _magBigMat; // 放大镜放大结果(170×170),跨帧复用
        private long _lastStatusTicks; // StatusText 降频(每 250ms 最多更新一次)
        private int _pendingFrameWrite; // 待落地的预览帧数(0/1):同一时刻只挂一帧,后帧覆盖前帧
        private volatile bool _windowShown; // 窗口是否已打开(VM 是单例:未打开时不得启动预览抓帧)
        private TrustSP.Views.ImageEditorWindow? _captureHookedEditor; // 已挂 CaptureRequested 的编辑器窗口(防重复挂/关闭时摘除)

        [ObservableProperty]
        private BitmapSource? _frameImage;
        [ObservableProperty]
        private bool _isFrozen;
        [ObservableProperty]
        private bool _isLive = true;
        [ObservableProperty]
        private int _previewIntervalMs = DefaultIntervalMs;
        [ObservableProperty]
        private string _statusText = "等待画面 — 点击【抓取画面】或保持实时预览";
        [ObservableProperty]
        private string _damoText = "";
        [ObservableProperty]
        private PickPointItem? _selectedPick;
        [ObservableProperty]
        private bool _isColorPickerTab = true;
        [ObservableProperty]
        private bool _isEditorTab;
        [ObservableProperty]
        private bool _magnifierOn = true;

        // —— 截图器：自动保存（写回 _cfg，DevToolsConfig 已挂 HookAutoSave → 500ms 自动落盘） ——
        [ObservableProperty]
        private bool _autoSaveEnabled;
        [ObservableProperty]
        private int _autoSaveCount = 1;
        [ObservableProperty]
        private int _autoSaveIntervalMs = 500;
        [ObservableProperty]
        private string _autoSavePath = DevToolsConfig.DefaultAutoSavePath;

        /// <summary>自动保存开启时「保存图像 / 保存」置灰：截图已即时落盘。</summary>
        public bool CanManualSave => !AutoSaveEnabled;

        /// <summary>只有张数 &gt; 1 时连拍间隔才有意义。</summary>
        public bool IsBurst => AutoSaveCount > 1;

        public ObservableCollection<PickPointItem> Picks { get; } = new();

        public DevToolsWindowViewModel(
            IGameService game,
            IClipboardService clipboard,
            IFileDialogService fileDialogs,
            ILogService log,
            IConfigService configService,
            NteRenderContextManager render,
            MagnifierService magnifier,
            ImageEditorWindowService editorWindows,
            IShellService shell)
        {
            _game = game;
            _clipboard = clipboard;
            _fileDialogs = fileDialogs;
            _log = log;
            _configService = configService;
            _render = render;
            _magnifier = magnifier;
            _editorWindows = editorWindows;
            _shell = shell;

            // 编辑器打开/关闭 → 挂起/恢复实时预览(只影响内部取帧,不改用户开关位置)
            _editorWindows.VisibilityChanged += OnEditorVisibilityChanged;

            _cfg = _configService.Load().DevTools;
            DevToolsLegacyMigrator.TryMigrate(_cfg);

            for (int i = 1; i <= PickSlots; i++)
                Picks.Add(new PickPointItem(i));
            LoadPicksFromConfig();
            foreach (var p in Picks)
                p.PropertyChanged += (_, _) => { RefreshDamo(); SaveSoon(); };

            // 打开窗口时，当前目标槽指向第一个还没填的组；全满则回到第 1 组
            SelectedPick = Picks.FirstOrDefault(p => !p.Enabled) ?? Picks[0];

            _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveDebounce.Tick += (_, _) => { _saveDebounce.Stop(); SavePicksNow(); };

            // 构造期必须直接写后备字段:VM 是 DI 单例,走属性 setter 会触发
            // OnPreviewIntervalMsChanged → StartLive(),导致软件一启动(窗口还没打开)就在后台每 500ms 抓帧。
            // 直接写字段不触发 OnChanged,启动期间零抓帧;窗口打开后由 OnWindowOpened 决定是否开始。
            _previewIntervalMs = Math.Clamp(_cfg.PreviewIntervalMs, MinIntervalMs, MaxIntervalMs);
            _isLive = true;
            _isColorPickerTab = true; // 默认停在取色器页(两个页签互斥,避免右栏两边都隐藏)
            _autoSaveEnabled = _cfg.AutoSave;
            _autoSaveCount = Math.Clamp(_cfg.AutoSaveCount, 1, 10);
            _autoSaveIntervalMs = Math.Clamp(_cfg.AutoSaveIntervalMs, 50, 5000);
            _autoSavePath = string.IsNullOrWhiteSpace(_cfg.AutoSavePath) ? DevToolsConfig.DefaultAutoSavePath : _cfg.AutoSavePath;
            _magnifier.Enabled = true;
        }

        // ============ 配置变更响应 ============

        partial void OnMagnifierOnChanged(bool value) => _magnifier.Enabled = value;

        // 页签互斥:两个互斥 bool 用 setter 同步;注意这里只改对方的值,不改自己,
        // 否则会在 setter 里互相回写导致两个都变成 false(右栏空白)。
        partial void OnIsColorPickerTabChanged(bool value)
        {
            if (value && IsEditorTab)
                IsEditorTab = false;
        }

        partial void OnIsEditorTabChanged(bool value)
        {
            if (value && IsColorPickerTab)
                IsColorPickerTab = false;
        }

        partial void OnIsLiveChanged(bool value)
        {
            if (value && !IsFrozen) StartLive();
            else StopLive();
        }

        partial void OnIsFrozenChanged(bool value)
        {
            if (value) StopLive();
            else if (IsLive) StartLive();
        }

        partial void OnPreviewIntervalMsChanged(int value)
        {
            _cfg.PreviewIntervalMs = value;
            if (IsLive && !IsFrozen) StartLive();
        }

        partial void OnAutoSaveEnabledChanged(bool value)
        {
            _cfg.AutoSave = value;
            OnPropertyChanged(nameof(CanManualSave));
            _log.LogDebug($"[工具箱] 自动保存 {(value ? "开启" : "关闭")}，手动保存按钮随置灰状态切换");
        }

        partial void OnAutoSaveCountChanged(int value)
        {
            int v = Math.Clamp(value, 1, 10);
            if (v != value) { _autoSaveCount = v; OnPropertyChanged(nameof(AutoSaveCount)); }
            _cfg.AutoSaveCount = v;
            OnPropertyChanged(nameof(IsBurst));
            _log.LogDebug($"[工具箱] 每次截图张数 = {v}（原始输入 {value}）");
        }

        partial void OnAutoSaveIntervalMsChanged(int value)
        {
            int v = Math.Clamp(value, 50, 5000);
            if (v != value) { _autoSaveIntervalMs = v; OnPropertyChanged(nameof(AutoSaveIntervalMs)); }
            _cfg.AutoSaveIntervalMs = v;
            _log.LogDebug($"[工具箱] 连拍间隔 = {v}ms（原始输入 {value}）");
        }

        partial void OnAutoSavePathChanged(string value)
        {
            _cfg.AutoSavePath = string.IsNullOrWhiteSpace(value) ? DevToolsConfig.DefaultAutoSavePath : value.Trim();
            _log.LogDebug($"[工具箱] 自动保存路径 = {_cfg.AutoSavePath}");
        }

        // ============ 取色表命令 ============

        [RelayCommand]
        private void ClearPicks()
        {
            foreach (var p in Picks) p.Reset();
            SelectedPick = Picks[0];
            RefreshDamo();
            SaveSoon();
            StatusText = "取色表已清空 · 下一组 第 1 组";
        }

        [RelayCommand]
        private void CopyDamo()
        {
            if (string.IsNullOrEmpty(DamoText))
            {
                StatusText = "格式为空:先在画面上取色并勾选启用";
                return;
            }
            CopyText(DamoText);
            StatusText = "已复制多点找色格式";
            _log.LogInfo($"[工具箱] 已复制格式({DamoText.Split('|').Length} 点,1080P 逻辑坐标)");
        }

        public void CopyText(string text) => _clipboard.SetText(text);

        // ============ 目录工具 ============

        /// <summary>截图默认目录: UserData\DeveloperTools\DeveloperTools_Image(不存在自动创建)</summary>
        public static string ImageDir
        {
            get
            {
                string target = Path.Combine(FindUserDataRoot(), "DeveloperTools", "DeveloperTools_Image");
                Directory.CreateDirectory(target); // 幂等:已存在不会报错
                return target;
            }
        }

        /// <summary>从 exe 目录向上最多 6 级找已有的 UserData 根(兼容 bin\Debug 与发布目录)。
        /// internal：图集导出（ScreenshotEditorViewModel.MultiCanvas）共用同一解析，保证截图与图集落在同一个 UserData。</summary>
        internal static string FindUserDataRoot()
        {
            string? cur = AppContext.BaseDirectory;
            for (int i = 0; i < 6 && cur != null; i++)
            {
                string candidate = Path.Combine(cur, "UserData");
                if (Directory.Exists(candidate))
                    return candidate;
                cur = Path.GetDirectoryName(cur);
            }
            return Path.Combine(AppContext.BaseDirectory, "UserData"); // 没找到:落回 exe 旁,首次保存时自动建
        }

        // ============ 取色表持久化 ============

        private void RefreshDamo()
        {
            DamoText = string.Join("|", Picks
                .Where(p => p.Enabled && !string.IsNullOrEmpty(p.RgbHex))
                .Select(p => $"{p.Logical},{p.RgbHex.ToLowerInvariant()}-{(string.IsNullOrWhiteSpace(p.Bias) ? "000000" : p.Bias.Trim().ToLowerInvariant())}"));
        }

        private void SaveSoon()
        {
            _saveDebounce.Stop();
            _saveDebounce.Start();
        }

        private void SavePicksNow() => _configService.Update(c =>
        {
            c.DevTools.Picks = Picks.Select(p => new DevToolsPickState { Enabled = p.Enabled, Logical = p.Logical, RgbHex = p.RgbHex, Bias = p.Bias }).ToList();
        });

        private void LoadPicksFromConfig()
        {
            int n = Math.Min(_cfg.Picks.Count, Picks.Count);
            for (int i = 0; i < n; i++)
            {
                var s = _cfg.Picks[i];
                if (!string.IsNullOrEmpty(s.RgbHex))
                    FillSlot(Picks[i], s.Logical, s.RgbHex, string.IsNullOrWhiteSpace(s.Bias) ? "000000" : s.Bias, s.Enabled);
            }
            RefreshDamo();
        }

        private void FillSlot(PickPointItem slot, string logical, string rgbHex, string bias = "000000", bool enabled = true)
        {
            var hex = rgbHex.TrimStart('#');
            if (hex.Length != 6) return;
            int r = Convert.ToInt32(hex[..2], 16), g = Convert.ToInt32(hex.Substring(2, 2), 16), b = Convert.ToInt32(hex[4..], 16);
            var (h, s, v) = RgbToHsvDamo(r, g, b);
            slot.Fill(logical, rgbHex.ToUpperInvariant(), $"{h}.{s}.{v}", ((299 * r + 587 * g + 114 * b) / 1000).ToString(), bias, enabled);
        }

        private static (int h, int s, int v) RgbToHsvDamo(int r, int g, int b)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double delta = max - min;
            double hue = 0;
            if (delta > 0)
            {
                if (max == rf) hue = 60 * (((gf - bf) / delta) % 6);
                else if (max == gf) hue = 60 * ((bf - rf) / delta + 2);
                else hue = 60 * ((rf - gf) / delta + 4);
                if (hue < 0) hue += 360;
            }
            return ((int)Math.Round(hue / 360.0 * 255), (int)Math.Round(max == 0 ? 0 : delta / max * 255), (int)Math.Round(max * 255));
        }
    }
}
