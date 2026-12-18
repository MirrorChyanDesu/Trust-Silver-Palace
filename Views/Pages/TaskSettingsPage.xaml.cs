using System.Windows.Controls;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class TaskSettingsPage : UserControl
    {
        public TaskSettingsPage(TaskSettingsPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}