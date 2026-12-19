using System.Windows;
using System.Windows.Controls;
using TrustSP.Views.Windows;

namespace TrustSP.Views.Pages.Components
{
    public partial class CaptureCardControl : UserControl
    {
        public CaptureCardControl() => InitializeComponent();

        /// <summary>「同时启用抓包工具」行的「文档」按钮：打开软件内文档（规范 4.4：ShowDoc 仅在 View code-behind 调用）。</summary>
        private void OpenCaptureWithEngineDoc_Click(object sender, RoutedEventArgs e)
        {
            DocViewerWindow.ShowDoc("抓包与网卡设置", "UsageGuide_NetworkCapture.md");
        }

        /// <summary>「截图画面预览」行的「文档」按钮：截图画面预览与画中画窗口说明。</summary>
        private void OpenPipDoc_Click(object sender, RoutedEventArgs e)
        {
            DocViewerWindow.ShowDoc("截图画面预览与画中画", "capture-pip.md");
        }

        /// <summary>「游戏窗口分辨率」行的「文档」按钮：窗口模式与分辨率缩放说明。</summary>
        private void OpenWindowModeDoc_Click(object sender, RoutedEventArgs e)
        {
            DocViewerWindow.ShowDoc("游戏窗口分辨率", "window-mode.md");
        }
    }
}