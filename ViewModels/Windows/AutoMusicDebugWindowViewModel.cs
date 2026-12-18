using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Imaging;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.TaskModules;   //     Owner 类型需要

namespace TrustSP.ViewModels
{
    public partial class AutoMusicDebugWindowViewModel : ObservableObject
    {
        [ObservableProperty] private BitmapSource? _previewImage;
        public ObservableCollection<string> Logs { get; } = new();
        public event EventHandler? DebugWindowClosed;

        public AutoMusicViewModel? Owner { get; set; }

        private readonly IDispatcherService _dispatcher;

        // 调度服务由创建它的自动音游 VM 传入：本类不经过依赖容器创建，不能自己去拿 Application.Current
        public AutoMusicDebugWindowViewModel(IDispatcherService dispatcher)
        {
            _dispatcher = dispatcher;
        }

        public void UpdatePreviewImage(BitmapSource bmp)
        {
            _dispatcher.BeginInvoke(() =>
            {
                PreviewImage = bmp;
            }, System.Windows.Threading.DispatcherPriority.Render);
        }

        public void AddLog(string message)
        {
            _dispatcher.BeginInvoke(() =>
            {
                Logs.Add($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
                if (Logs.Count > 50) Logs.RemoveAt(0);
            });
        }

        public void NotifyWindowClosed()
        {
            DebugWindowClosed?.Invoke(this, EventArgs.Empty);
        }
    }
}
