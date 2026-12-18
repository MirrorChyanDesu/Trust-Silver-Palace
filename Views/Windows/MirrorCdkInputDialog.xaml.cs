using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;
// 项目全局引入了 System.Windows.Forms，其 KeyEventArgs 与 WPF 的撞名，
// 这里显式别名到 WPF 的 KeyEventArgs，消除 CS0104
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace TrustSP.Views.Windows
{
    public partial class MirrorCdkInputDialog : FluentWindow
    {
        /// <summary>用户输入并确认后的 CDK（已 Trim）</summary>
        public string? Cdk => CdkBox.Text?.Trim();

        public MirrorCdkInputDialog()
        {
            InitializeComponent();
            Loaded += (_, _) => CdkBox.Focus();
        }

        private void OnCdkBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) OnConfirmClick(sender, new RoutedEventArgs());
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(CdkBox.Text))
            {
                CdkBox.Focus();
                return; // 空 CDK 不允许确定
            }
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void OnGetCdkClick(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://mirrorchyan.com/zh/get-start") { UseShellExecute = true });
            }
            catch { }
        }
    }
}
