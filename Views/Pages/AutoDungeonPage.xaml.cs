using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class AutoDungeonPage : UserControl
    {
        public AutoDungeonPage(AutoDungeonPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
