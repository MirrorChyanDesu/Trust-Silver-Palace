using System;              
using System.Windows;
using TrustSP.ViewModels;
using WPoint = System.Windows.Point;

namespace TrustSP.Views
{
	/// <summary>
	/// 图像编辑器窗口 —— 核心部分：生命周期、VM 事件挂钩、拖动状态清理、文档按钮。
	/// 画布交互按职责拆在 partial 文件（同一个类，零逻辑差异）：
	/// ImageEditorWindow.Selection.cs —— 选区常驻绘制 + 坐标换算
	/// ImageEditorWindow.Canvas.cs —— 画布鼠标交互（缩放/平移/各工具）
	/// ImageEditorWindow.Keyboard.cs —— 窗口级快捷键
	/// </summary>
	public partial class ImageEditorWindow : Wpf.Ui.Controls.FluentWindow
	{
		private ScreenshotEditorViewModel? Vm => DataContext as ScreenshotEditorViewModel;

		private WPoint? _selStart;                 // 框选起点(图像像素坐标)
		private WPoint? _panLast;                  // 移动画布平移起点
		private (int Ox, int Oy)? _moveGrabOffset; // 移动选区:抓取点相对选区左上角的偏移

		// 空格拖拽平移画布
		private bool _spaceDown;                   // 空格是否按下
		private bool _panning;                     // 正在空格拖拽平移
		private WPoint _panOrigin;                 // 按下时鼠标在 ScrollViewer 中的位置
		private double _panH0;                     // 按下时的水平滚动偏移
		private double _panV0;                     // 按下时的垂直滚动偏移
		private System.Windows.Input.Cursor? _cursorBackup; // 空格按下时备份的光标

		public ImageEditorWindow()
		{
			InitializeComponent();
			Loaded += (_, _) => HookVm();
			Closed += (_, _) => UnhookVm();
		}

		// ============ VM 事件挂钩(选区重绘) ============
		private ScreenshotEditorViewModel? _hooked;

		private void HookVm()
		{
			var vm = Vm;
			if (vm == null || _hooked == vm) return;
			_hooked = vm;
			vm.SelectionVisualChanged += RedrawSel;
			vm.CanvasImageUpdated += OnCanvasImageUpdated; //  WriteableBitmap 后需主动重绘
			vm.PropertyChanged += Vm_PropertyChanged;
			RedrawSel();
		}

		private void UnhookVm()
		{
			var vm = _hooked;
			_hooked = null;
			if (vm == null) return;
			vm.SelectionVisualChanged -= RedrawSel;
			vm.CanvasImageUpdated -= OnCanvasImageUpdated;
			vm.PropertyChanged -= Vm_PropertyChanged;
		}

		/// <summary>VM 原地更新了同一块 WriteableBitmap(WPF 不会自动重绘),这里强制刷新画布。</summary>
		private void OnCanvasImageUpdated()
		{
			EditorImageCtl.InvalidateVisual();
		}

		private void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(ScreenshotEditorViewModel.Scale))
			{
				RedrawSel();
			}
			// 切换画布（游戏画布 ↔ 图集画布）：清理拖动残留 + 重绘
			else if (e.PropertyName == nameof(ScreenshotEditorViewModel.ActiveCanvas))
			{
				ResetDragState();
			}
			// 图像被替换(裁剪 / 载入图片 / 撤销)后,清理拖动残留状态
			else if (e.PropertyName == nameof(ScreenshotEditorViewModel.EditorImage))
			{
				// 画布改用复用 WriteableBitmap 原地更新后,画笔拖动不再走这条分支;
				// 这里仍然保护"换图"(尺寸变化/载入/裁剪)时释放鼠标捕获。
				if (sender is ScreenshotEditorViewModel editor && editor.IsBrushStrokeActive) return;
				ResetDragState();
			}
		}

		/// <summary>图像替换(裁剪/载入/撤销)后:清拖动起点、释放鼠标捕获、重绘常驻选区。</summary>
		private void ResetDragState()
		{
			_selStart = null;
			_panLast = null;
			_moveGrabOffset = null; // ③ 移动选区状态一并清理
			if (EditorEventGrid.IsMouseCaptured) EditorEventGrid.ReleaseMouseCapture();
			RedrawSel();
		}

		// ============ 文档 ============
		private void OpenDoc_Click(object sender, RoutedEventArgs e) =>
			TrustSP.Views.Windows.DocViewerWindow.ShowDoc("图像编辑器", "UsageGuide_ImageEditor.md");

		// ============ 编辑器内截图 ============
		/// <summary>【截图】按钮点击 → 通知外部抓取游戏最新画面。
		/// 实际抓帧在 DevToolsWindowViewModel（它在本窗口打开时订阅此事件），
		/// 抓到的帧经 ImageEditorWindowService.Show() 回载本编辑器。</summary>
		public event Action? CaptureRequested;

		private void Capture_Click(object sender, RoutedEventArgs e) => CaptureRequested?.Invoke();
	}
}
