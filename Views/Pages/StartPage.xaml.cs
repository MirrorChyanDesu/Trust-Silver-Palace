using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class StartPage : UserControl
    {
        public StartPage(StartPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}