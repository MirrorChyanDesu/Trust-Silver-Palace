using TrustSP.ViewModels;

namespace TrustSP.Views.Pages
{
    /// <summary>万能事务容器页：ListBox 卡片列表，4 个活动各一张 CardExpander 卡片。</summary>
    public partial class UniversalTasksView : UserControl
    {
        public UniversalTasksView(UniversalTasksViewModel viewModel)
        {
            DataContext = viewModel;
            InitializeComponent();
        }
    }
}
