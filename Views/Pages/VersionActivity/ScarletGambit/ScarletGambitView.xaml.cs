using System.Windows.Controls;
using TrustSP.ViewModels.Pages.VersionActivity.ScarletGambit;

namespace TrustSP.Views.Pages.VersionActivity.ScarletGambit
{
    /// <summary>
    /// 红藤秘弈自动出牌子页：由 DI 创建（版本活动列表行内展开），DataContext 为 AutomationViewModel。
    /// </summary>
    public partial class ScarletGambitView : UserControl
    {
        public AutomationViewModel ViewModel { get; }

        public ScarletGambitView(AutomationViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = ViewModel;
            InitializeComponent();
        }
    }
}