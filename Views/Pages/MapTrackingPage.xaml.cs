using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class MapTrackingPage : UserControl
    {
        public MapTrackingPage(MapTrackingPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;

            // 路线走位标签页：页面从 DI 解析（构造注入 PathPlayerPageViewModel），并立即刷新路线列表
            if (App.ServiceProvider?.GetService<PathPlayerPage>() is { } pathPlayerPage)
            {
                PathPlayerHost.Content = pathPlayerPage;
                App.ServiceProvider.GetService<PathPlayerPageViewModel>()?.RefreshRoutesCommand.Execute(null);
            }
        }
    }
}
