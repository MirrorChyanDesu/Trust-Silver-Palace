using System;
using System.Windows;
using System.Windows.Navigation;
using Wpf.Ui;
using TrustSP.Views.Pages;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Windows
{
    public partial class StartErrorWindow : Wpf.Ui.Controls.FluentWindow
    {
        public StartErrorWindow()
        {
            InitializeComponent();

            // 无 Owner 时（如快捷键触发、主窗未就绪）CenterOwner 会退化为屏幕左上角，
            // 这里统一兜底为居中，保证置顶激活时肉眼可见。
            this.Loaded += (_, _) =>
            {
                if (Owner == null)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + (wa.Height - ActualHeight) / 2;
                }
            };
        }

        private void GotoCapture_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var startPageVm = App.ServiceProvider?.GetService(typeof(StartPageViewModel)) as StartPageViewModel;
                startPageVm?.HandleAppNavigation("goto-interval"); // goto-interval 和 goto-engine 会触发 IsCaptureExpanderExpanded = true

                var navService = App.ServiceProvider?.GetService(typeof(INavigationService)) as INavigationService;
                navService?.Navigate(typeof(StartPage));

                this.Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StartErrorWindow] 跳转失败: {ex.Message}");
                this.Close(); 
            }
        }
    }
}