using System.Windows;
using TrustSP.ViewModels.Pages;
using TrustSP.Views.Pages;

namespace TrustSP.Views.Windows
{
    /// <summary>抽卡分析独立窗口（不占用主窗口页面区）。宿主复用 GachaAnalysisPage。</summary>
    public partial class GachaAnalyzerWindow : Window
    {
        public GachaAnalyzerWindow(GachaAnalysisPageViewModel viewModel)
        {
            InitializeComponent();
            Host.Content = new GachaAnalysisPage(viewModel);
        }

        private void OnMinimize_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState.Minimized;

        private void OnClose_Click(object sender, RoutedEventArgs e)
            => Close();
    }
}
