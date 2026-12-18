using System;
using System.IO;
using System.Windows.Media.Imaging;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Windows;
using Wpf.Ui.Controls;

namespace TrustSP.Views.Windows
{
    /// <summary>字体包下载窗口。背景/文字用主题资源刷，自动跟随浅色/深色。</summary>
    public partial class FontDownloadWindow : FluentWindow
    {
        private readonly ILogService? _log;
        private readonly FontDownloadWindowViewModel _vm;

        public FontDownloadWindow(FontDownloadWindowViewModel vm, ILogService? log = null)
        {
            InitializeComponent();
            _log = log;
            _vm = vm;
            DataContext = vm;
            vm.CloseRequested += () => { try { Close(); } catch { } };
            Loaded += (_, _) =>
            {
                LoadLogo();
                _vm.Start();
            };
        }

        private void LoadLogo()
        {
            // 优先按 Resource(pack URI) 读，读不到按输出目录散文件读，都没有就记日志并隐藏图片区
            try
            {
                Logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.png"));
                return;
            }
            catch { }

            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Assets", "titlelogo.png");
                if (File.Exists(path))
                {
                    Logo.Source = new BitmapImage(new Uri(path, UriKind.Absolute));
                    return;
                }
                _log?.Log("[字体] 下载窗口：Assets\\titlelogo.png 未找到（既不在项目资源里，输出目录也没有），已隐藏图片区。");
            }
            catch (Exception ex)
            {
                _log?.Log("[字体] 下载窗口：加载 titlelogo.png 失败: " + ex.Message);
            }
            Logo.Visibility = System.Windows.Visibility.Collapsed;
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _vm.Cancel(); // 提前关窗时终止后台下载
        }
    }
}
