using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class RealTimePage : UserControl
    {
        public RealTimePage(RealTimePageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}