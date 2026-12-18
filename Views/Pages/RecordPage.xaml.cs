using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class RecordPage : UserControl
    {
        public RecordPage(RecordPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}