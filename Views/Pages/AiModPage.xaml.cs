using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrustSP.Helpers.Presentation;

namespace TrustSP.Views.Pages
{
    public partial class AiModPage : System.Windows.Controls.UserControl
    {
        public AiModPage()
        {
            InitializeComponent();
            ForeignList.ItemsSource = AiMod.Models.Where(m => m.Region == "国外").ToList();
            ChinaList.ItemsSource = AiMod.Models.Where(m => m.Region == "国内").ToList();
        }

        private async void OnAiCardClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AiInfo ai)
                await AiMod.ShowAsync(ai);
        }

        private async void OnCopyDocClick(object sender, RoutedEventArgs e)
            => await ApiDoc.CopyToClipboardAsync();
    }
}
