using Wpf.Ui.Controls;

namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 小地图取值预览窗口：展示按地图追踪配置裁出的小地图取值区画面。
    /// DataContext 由 WindowService 注入 MinimapPreviewWindowViewModel。
    /// </summary>
    public partial class MinimapPreviewWindow : FluentWindow
    {
        public MinimapPreviewWindow() => InitializeComponent();
    }
}
