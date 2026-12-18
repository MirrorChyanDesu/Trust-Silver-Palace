using System;
using System.Windows;
using OpenCvSharp;
using TrustSP.ViewModels;
using TrustSP.Views;

namespace TrustSP.Services.Toolkit
{
    /// <summary>
    /// 图像编辑器独立窗口( 样式):单例管理。
    /// 【截图】传新帧进来 / 【编辑】复开继续编;VM 的 CloseRequested → 关窗(保存返回/放弃更改)。
    /// </summary>
    public class ImageEditorWindowService
    {
        private ImageEditorWindow? _window;
        private readonly ScreenshotEditorViewModel _vm;

        /// <summary>编辑器开/关广播:工具箱据此挂起/恢复实时预览,避免编辑期间 20fps 位图写入和整图重建叠加卡 UI。</summary>
        public event Action<bool>? VisibilityChanged;

        /// <summary>编辑器窗口当前是否打开（热键侧据此决定执行还是静默跳过）。</summary>
        public bool IsOpen => _window != null && _window.IsLoaded && _window.IsVisible;

        public ImageEditorWindowService(ScreenshotEditorViewModel vm)
        {
            _vm = vm;
            _vm.CloseRequested += () => _window?.Close(); // 构造时订阅一次,窗口换了几轮都有效
        }

        public void Show(Mat? initialBgr)
        {
            if (initialBgr != null) _vm.LoadFromFrame(initialBgr); // 所有权移交编辑器
            if (_window == null || !_window.IsVisible)
            {
                _window = new ImageEditorWindow { DataContext = _vm };
                if (Application.Current?.MainWindow is { IsVisible: true } owner)
                {
                    _window.Owner = owner;
                    _window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                else
                {
                    _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                _window.Closed += (_, _) =>
                {
                    _window = null;
                    _vm.ReleaseBuffers();               // 关窗释放画布位图/合成缓冲/撤销栈
                    VisibilityChanged?.Invoke(false);   // 编辑器关闭 → 通知恢复预览
                };
                _window.Show();
                VisibilityChanged?.Invoke(true);        // 编辑器打开 → 通知挂起预览
            }
            else
            {
                _window.Activate();
            }
        }
    }
}
