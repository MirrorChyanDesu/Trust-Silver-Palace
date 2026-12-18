using System.Windows;
using System.Windows.Controls;
using TrustSP.ViewModels;

namespace TrustSP.Views.Windows.ImageEditor
{
    /// <summary>
    /// 左工具条：全部命令/绑定指向 ScreenshotEditorViewModel（DataContext 继承自窗口）。
    /// 仅保留「选色 / 交换」三个视图事件（系统 ColorDialog），与窗口原实现一致。
    /// </summary>
    public partial class ImageEditorToolbar : UserControl
    {
        public ImageEditorToolbar() => InitializeComponent();

        private ScreenshotEditorViewModel? Vm => DataContext as ScreenshotEditorViewModel;

        private void ChooseForegroundColor_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
            try
            {
                dialog.Color = System.Drawing.ColorTranslator.FromHtml(vm.RgbInput);
            }
            catch { }
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                vm.SetCurrentColor(dialog.Color.R, dialog.Color.G, dialog.Color.B);
                vm.StatusText = $"前景色 {vm.RgbInput}，用于画笔和油漆桶";
            }
        }

        private void ChooseBackgroundColor_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
            try
            {
                dialog.Color = System.Drawing.ColorTranslator.FromHtml(vm.BackgroundRgbInput);
            }
            catch { }
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                vm.SetBackgroundColor(dialog.Color.R, dialog.Color.G, dialog.Color.B);
        }

        private void SwapColors_Click(object sender, RoutedEventArgs e) => Vm?.SwapColorsCommand.Execute(null);
    }
}
