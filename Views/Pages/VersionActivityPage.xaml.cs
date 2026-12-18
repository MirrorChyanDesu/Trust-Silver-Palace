using System.Windows.Controls;
using TrustSP.ViewModels.Pages;
using TrustSP.Views.Pages;


namespace TrustSP.Views.Pages
{
    /// <summary>
    /// 版本活动总页面。与项目现有页面一致：UserControl，无 INavigableView。
    /// </summary>
    public partial class VersionActivityPage : UserControl
    {
        public VersionActivityPageViewModel ViewModel { get; }

        public VersionActivityPage(VersionActivityPageViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = ViewModel;
            InitializeComponent();
        }
    }
}
