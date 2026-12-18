using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class AssistantPage : UserControl
    {
        public AssistantPage(AssistantPageViewModel viewModel)
        {
            InitializeComponent();
            this.DataContext = viewModel;
        }
    }
}