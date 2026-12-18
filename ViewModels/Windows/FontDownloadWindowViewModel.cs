using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Services.Interfaces;
using Windows.Foundation.Diagnostics;

namespace TrustSP.ViewModels.Windows
{
    /// <summary>字体下载窗口 VM：进度、状态开关、取消。
    /// 状态文字不在这里写死——XAML 里用 helpers:Trans 放了四种状态的译文，VM 只切换显示哪个。</summary>
    public partial class FontDownloadWindowViewModel : ObservableObject
    {
        private readonly IFontDownloadService _downloadService;
        private readonly CancellationTokenSource _cts = new();

        [ObservableProperty] private double _progressPercent;          // 0~100
        [ObservableProperty] private bool _isDownloading = true;       // 下载中（进度条下方显示百分比）
        [ObservableProperty] private bool _isDone;                     // 下载完成
        [ObservableProperty] private bool _isCancelled;                // 已取消
        [ObservableProperty] private bool _isFailed;                   // 下载失败
        [ObservableProperty] private int _extractedCount;              // 解压出的字体文件数量
        [ObservableProperty] private string _errorDetail = "";         // 失败详情（异常原文，不翻译）

        /// <summary>请求关闭窗口（由窗口 code-behind 挂接）。</summary>
        public Action? CloseRequested;

        public FontDownloadWindowViewModel(IFontDownloadService downloadService)
            => _downloadService = downloadService;

        /// <summary>窗口 Loaded 时调用，开始下载。</summary>
        public void Start() => _ = RunAsync();

        private async Task RunAsync()
        {
            try
            {
                var progress = new Progress<double>(p => ProgressPercent = Math.Min(p, 100));
                int count = await _downloadService.DownloadAndExtractAsync(progress, _cts.Token);
                ProgressPercent = 100;
                ExtractedCount = count;
                IsDownloading = false;
                IsDone = true;
                await Task.Delay(1200);   // 停留 1.2 秒让用户看到结果，然后自动关窗
                CloseRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
                IsDownloading = false;
                IsCancelled = true;
            }
            catch (Exception ex)
            {
                ErrorDetail = ex.Message;
                IsDownloading = false;
                IsFailed = true;
            }
        }

        [RelayCommand]
        private void CancelOrClose()
        {
            _cts.Cancel();
            CloseRequested?.Invoke();
        }

        /// <summary>窗口被标题栏 X 关掉时也要终止下载。</summary>
        public void Cancel() => _cts.Cancel();
    }
}
