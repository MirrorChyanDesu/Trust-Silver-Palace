using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace TrustSP.Views.Pages
{
    /// <summary>
    /// 友情链接页：卡片展示外部站点，整卡点击后用系统默认浏览器打开卡片 Tag 中的地址。
    /// 当前为纯 XAML 静态占位内容，不依赖 ViewModel；后续要接动态数据时再抽集合绑定即可。
    /// </summary>
    public partial class CommunityLinksPage : UserControl
    {
        public CommunityLinksPage()
        {
            InitializeComponent();
        }

        private void OpenLink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string url } || string.IsNullOrWhiteSpace(url))
                return;

            try
            {
                // UseShellExecute=true 才会交给系统默认浏览器打开，而不是把 URL 当可执行文件启动
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"无法打开链接：{ex.Message}", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }
}