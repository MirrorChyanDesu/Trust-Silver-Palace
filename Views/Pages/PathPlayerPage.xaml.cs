using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class PathPlayerPage : UserControl
    {
        public PathPlayerPage(PathPlayerPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
