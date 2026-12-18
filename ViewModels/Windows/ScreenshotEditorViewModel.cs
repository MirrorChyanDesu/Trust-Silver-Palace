using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Presentation;
using TrustSP.Models.Toolkit;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Toolkit;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point2f = OpenCvSharp.Point2f;
using Rect = OpenCvSharp.Rect;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 图像编辑器 VM —— 主文件：字段、可观察属性、选区状态、事件、构造、工具切换、载入/释放。
    /// 其余按职责拆在 partial 文件（同一个类，逻辑零改动）：
    ///   .Render      合成 / 刷新 / 放大镜
    ///   .Undo        撤销 / 重做栈 + 还原
    ///   .Selection   选区 / 魔棒 / 删除选区 / 自动剪裁
    ///   .Paint       吸管 / 画笔 / 油漆桶 + RGB 框与颜色表持久化
    ///   .Commands    缩放 / 颜色表命令 / 二值化 / 载入 / 保存
    ///   .MultiCanvas 多画布 + 图层 + 图集导出（FEAT-002~006）
    /// </summary>
    public partial class ScreenshotEditorViewModel : ObservableObject
    {
        private const int MaxImageSide = 4000;
        private readonly IFileDialogService _fileDialogs;
        private readonly IClipboardService _clipboard;
        private readonly ILogService _log;
        private readonly IConfigService _configService;
        private readonly MagnifierService _magnifier;
        private readonly DevToolsConfig _cfg;
        private Mat? _editMat; // BGR 3通道
        /// <summary>_editMat 的替换/释放与放大镜后台读取互斥（use-after-dispose 防护）。</summary>
        private readonly object _editMatLock = new();
        private Mat? _mask; // 8UC1 透明掩膜(null=全不透明);255=保留 0=透明
        private Mat? _selectionMask; // 魔术棒不规则选区(null=矩形/圆形选区);255=选中

        // 【蚂蚁线】魔术棒选区轮廓:交给窗口自己画虚线/动画,VM 不再生成 overlay 位图
        private System.Windows.Point[][]? _selContours;

        private Mat? _originalMat; // 还原用:载入时的原图快照
        private OpenCvSharp.Point _lastBrushPoint;

        // ============ 多级撤销/重做栈（替代单槽位 _undoMat/_redoMat） ============
        private readonly List<(Mat Image, Mat? Mask)> _undoStack = new();
        private readonly List<(Mat Image, Mat? Mask)> _redoStack = new();
        private const long UndoMemoryBudgetBytes = 512L * 1024 * 1024; // 512MB 内存预算

        private bool _brushStrokeActive;
        private DateTime _lastMag = DateTime.MinValue;
        private System.Windows.Threading.DispatcherTimer? _colorsDebounce;
        private string? _savedPath; // 最近一次保存到的文件（防重复保存决策用）
        private bool _dirtySinceSave; // 保存之后内容是否又被改过
        private WriteableBitmap? _wb; // 编辑画布位图:复用,WritePixels 原地更新,避免每次 new 8MB
        private byte[]? _pixelBuffer; // 像素搬运缓冲:跨帧复用,避免每帧 new 8MB byte[]
        private DispatcherTimer? _refreshTimer; // 合并刷新:连续操作/拖动画笔时 40ms 最多刷一次
        private bool _refreshPending;
        private readonly object _magnifierLock = new(); // 放大镜后台计算互斥
        private bool _magnifierBusy;

        [ObservableProperty] private BitmapSource? _editorImage;
        [ObservableProperty] private BitmapSource? _selectionOverlay;
        [ObservableProperty] private EditorTool _currentTool = EditorTool.Move;
        [ObservableProperty] private double _scale = 1.0;
        [ObservableProperty] private string _rgbInput = "#000000";
        [ObservableProperty] private Brush _rgbSwatch = Brushes.Black;
        [ObservableProperty] private string _backgroundRgbInput = "#FFFFFF";
        [ObservableProperty] private Brush _backgroundSwatch = Brushes.White;
        [ObservableProperty] private int _fillTolerance = 10;
        [ObservableProperty] private int _brushWidth = 6;
        [ObservableProperty] private int _cropTolerance = 10;
        [ObservableProperty] private int _binThreshold = 128;
        [ObservableProperty] private string _rectResult = "";
        [ObservableProperty] private string _statusText = "";
        [ObservableProperty] private bool _canUndo;
        [ObservableProperty] private bool _canRedo;
        [ObservableProperty] private EditorColorItem? _selectedColor;

        public ObservableCollection<EditorColorItem> Colors { get; } = new();

        public event Action? CloseRequested;

        /// <summary>选区视觉状态变化(窗口重绘虚线/反选遮罩)。</summary>
        public event Action? SelectionVisualChanged;

        /// <summary>画布位图被原地更新(复用同一 WriteableBitmap 时 WPF 不会自动重绘,窗口需主动 InvalidateVisual)。</summary>
        public event Action? CanvasImageUpdated;

        // —— 选区状态(图像像素坐标)——
        public OpenCvSharp.Rect? SelRectPx { get; private set; }

        /// <summary>魔棒选区轮廓(图像像素坐标),供窗口画蚂蚁线;null = 无自由选区</summary>
        public System.Windows.Point[][]? SelContours
        {
            get => _selContours;
            private set { _selContours = value; OnPropertyChanged(); }
        }

        public bool SelIsCircle { get; private set; }
        public bool SelIsFreeform { get; private set; }
        public bool SelInverted { get; private set; }
        public bool HasSelection => SelRectPx != null;
        public bool HasFreeformSelection => _selectionMask != null;
        public bool IsBrushStrokeActive => _brushStrokeActive;
        public bool IsRectOrCircleTool => CurrentTool is EditorTool.Rect or EditorTool.Circle;
        public bool ShowMagicWandOptions => CurrentTool == EditorTool.MagicWand;
        public bool ShowBrushOptions => CurrentTool == EditorTool.Brush;

        public ScreenshotEditorViewModel(IFileDialogService fileDialogs, IClipboardService clipboard, ILogService log, IConfigService configService, MagnifierService magnifier)
        {
            _fileDialogs = fileDialogs;
            _clipboard = clipboard;
            _log = log;
            _configService = configService;
            _magnifier = magnifier;
            _cfg = _configService.Load().DevTools;
            DevToolsLegacyMigrator.TryMigrate(_cfg);
            FillTolerance = Math.Clamp(_cfg.FillTolerance, 0, 100);
            BrushWidth = Math.Clamp(_cfg.BrushWidth, 1, 100);
            CropTolerance = Math.Clamp(_cfg.CropTolerance, 0, 255);
            BinThreshold = Math.Clamp(_cfg.BinThreshold, 0, 255);
            foreach (var hex in _cfg.EditorColors.Take(50)) Colors.Add(new EditorColorItem(hex));
            //   空画布初始化已删除：多画布系统的字段在 MultiCanvas.cs，初始 ActiveCanvas = null（= 游戏画布）
        }

        partial void OnFillToleranceChanged(int value)
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (clamped != value)
            {
                FillTolerance = clamped;
                return;
            }
            _cfg.FillTolerance = clamped;
        }

        partial void OnBrushWidthChanged(int value)
        {
            int clamped = Math.Clamp(value, 1, 100);
            if (clamped != value)
            {
                BrushWidth = clamped;
                return;
            }
            _cfg.BrushWidth = clamped;
        }

        partial void OnCropToleranceChanged(int value) => _cfg.CropTolerance = value;
        partial void OnBinThresholdChanged(int value) => _cfg.BinThreshold = value;

        // ============ 工具模式(setter 只响应 true) ============
        public bool IsMoveTool { get => CurrentTool == EditorTool.Move; set { if (value) SetTool(EditorTool.Move); } }
        public bool IsMoveSelectionTool { get => CurrentTool == EditorTool.MoveSelection; set { if (value) SetTool(EditorTool.MoveSelection); } }
        public bool IsRectTool { get => CurrentTool == EditorTool.Rect; set { if (value) SetTool(EditorTool.Rect); } }
        public bool IsCircleTool { get => CurrentTool == EditorTool.Circle; set { if (value) SetTool(EditorTool.Circle); } }
        public bool IsMagicWandTool { get => CurrentTool == EditorTool.MagicWand; set { if (value) SetTool(EditorTool.MagicWand); } }
        public bool IsBrushTool { get => CurrentTool == EditorTool.Brush; set { if (value) SetTool(EditorTool.Brush); } }
        public bool IsFillTool { get => CurrentTool == EditorTool.Fill; set { if (value) SetTool(EditorTool.Fill); } }
        public bool IsPickTool { get => CurrentTool == EditorTool.Pick; set { if (value) SetTool(EditorTool.Pick); } }

        /// <summary>热键入口：切换当前工具（与左栏单选等效）。编辑器未打开时热键侧已拦截，不会调到这里。</summary>
        public void SetToolByHotkey(EditorTool tool) => SetTool(tool);

        private void SetTool(EditorTool tool)
        {
            if (CurrentTool == tool) return;
            if (_brushStrokeActive) EndBrushStroke();
            CurrentTool = tool;
            OnPropertyChanged(nameof(IsMoveTool));
            OnPropertyChanged(nameof(IsMoveSelectionTool));
            OnPropertyChanged(nameof(IsRectTool));
            OnPropertyChanged(nameof(IsCircleTool));
            OnPropertyChanged(nameof(IsMagicWandTool));
            OnPropertyChanged(nameof(IsBrushTool));
            OnPropertyChanged(nameof(IsFillTool));
            OnPropertyChanged(nameof(IsPickTool));
            OnPropertyChanged(nameof(IsRectOrCircleTool));
            OnPropertyChanged(nameof(ShowMagicWandOptions));
            OnPropertyChanged(nameof(ShowBrushOptions));
            _log.LogDebug($"[图像编辑] 工具切换: {tool}, 容差={FillTolerance}, 画笔宽度={BrushWidth}");
        }

        // ============ 载入 ============
        public void LoadFromFrame(Mat snapshotBgr)
        {
            if (ActiveCanvas != null) SwitchCanvas(null); //  新截图进来 → 视图切回游戏画布
            ClearUndoStack();
            ClearRedo();
            lock (_editMatLock)
            {
                _editMat?.Dispose();
                _editMat = snapshotBgr;
            }

            // 记录原图快照:还原按钮回到这里(LoadFromFrame 覆盖截图与本地文件两条载入路径)
            _originalMat?.Dispose();
            _originalMat = _editMat.Clone();
            _mask?.Dispose();
            _mask = null;
            ClearSelection();
            Scale = 1.0;
            RectResult = "";
            _savedPath = null; // 新图载入：清空保存关联，第一次【保存】重新自动命名
            _dirtySinceSave = false;
            _wb = null; // 旧画布位图尺寸/内容已无意义,下次按新尺寸重建
            // 画布/图层由 MultiCanvas.cs 管理
            RefreshImage();
            StatusText = $"已载入 {_editMat.Width}×{_editMat.Height}";
        }

        public Mat? GetEditMat() => _editMat;

        /// <summary>
        /// 编辑器关闭时释放大缓冲(画布位图 / 合成缓冲 / 撤销栈),避免下一次载入继续占用。
        /// 保留 _editMat 由 Service 决定是否释放。
        /// </summary>
        public void ReleaseBuffers()
        {
            _refreshTimer?.Stop();
            _refreshPending = false;
            EditorImage = null; // 视图仍引用着 _wb（最大 8MB），只置 _wb=null 清不掉这块内存
            _wb = null;
            _pixelBuffer = null;
            ClearUndoStack();
            ClearRedo();
            // 关窗只清撤销快照，图集画布的图层数据保留（用户重新打开可继续编辑）
            foreach (var c in AtlasCanvases)
            {
                c.ClearUndo();
                c.ClearRedo();
            }
        }
    }
}
