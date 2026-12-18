using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TrustSP.Models.Toolkit;
using TrustSP.ViewModels;

namespace TrustSP.Views.Windows.ImageEditor
{
    /// <summary>
    /// 画布标签栏。切换/关闭/新建/导出全部绑定到 ScreenshotEditorViewModel（DataContext 继承自窗口）。
    /// 仅保留两个视图事件：双击标签=重命名（转发命令）、「复制到画布」的动态目标画布菜单。
    /// </summary>
    public partial class ImageEditorCanvasTabs : UserControl
    {
        public ImageEditorCanvasTabs() => InitializeComponent();

        private ScreenshotEditorViewModel? Vm => DataContext as ScreenshotEditorViewModel;

        /// <summary>双击画布标签 = 重命名（转发到 VM 命令）。</summary>
        private void CanvasTab_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is EditorCanvas c)
                Vm?.RenameCanvasCommand.Execute(c);
        }

        /// <summary>复制到画布：弹出目标画布菜单；选「新建」→ 传 null，由 VM 自动新建画布。</summary>
        private void CopyToCanvasBtn_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null || !vm.IsGameCanvas) return;
            var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
            foreach (var c in vm.AtlasCanvases)
            {
                var target = c;
                var item = new MenuItem { Header = $"{c.Name}（{c.Layers.Count} 层）" };
                item.Click += (_, _) => vm.CopyToCanvasCommand.Execute(target);
                menu.Items.Add(item);
            }
            if (vm.AtlasCanvases.Count > 0) menu.Items.Add(new Separator());
            var create = new MenuItem { Header = "➕ 新建画布并复制" };
            create.Click += (_, _) => vm.CopyToCanvasCommand.Execute(null);
            menu.Items.Add(create);
            menu.IsOpen = true;
        }
    }
}
