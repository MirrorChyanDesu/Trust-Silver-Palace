using CommunityToolkit.Mvvm.ComponentModel;
using OpenCvSharp;
using System;
using System.Windows.Media;
using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Windows
{
    /// <summary>
    /// 小地图取值预览窗口 VM：展示按配置的取值圆心/半径从游戏画面裁出的小地图区域。
    /// 用于采集数据阶段观察"到底取到了什么"。
    /// </summary>
    public partial class MinimapPreviewWindowViewModel : ObservableObject
    {
        [ObservableProperty] private ImageSource? _minimapImage;
        [ObservableProperty] private string _statusText = "等待取值...";

        /// <summary>预览显示缩放倍数（1=原尺寸）</summary>
        [ObservableProperty] private double _previewZoom = 4.0;

        /// <summary>是否处于实时跟随模式（「查看朝向」打开时置 true，随朝向识别逐帧刷新）。</summary>
        [ObservableProperty] private bool _isLivePreview;

        /// <summary>窗口是否打开（由 WindowService 在 Show/Closed 时维护；实时推送据此判断是否继续）。</summary>
        public bool IsWindowOpen { get; set; }

        private readonly IDispatcherService _dispatcher;

        // 调度服务由创建它的页面 VM 传入：本类不经过依赖容器创建，不能自己去拿 Application.Current
        public MinimapPreviewWindowViewModel(IDispatcherService dispatcher)
        {
            _dispatcher = dispatcher;
        }

        /// <summary>
        /// 更新预览图与状态信息。
        /// Mat→BitmapSource 转换在调用线程同步完成（BitmapSource 已 Freeze），避免 sample 被调用方释放后仍被 UI 线程读取。
        /// </summary>
        /// <param name="sample">取值区图像（调用方负责 Dispose）。</param>
        /// <param name="info">状态文字（圆心/半径/尺寸等）。</param>
        /// <param name="previewZoom">预览显示缩放倍数。</param>
        public void UpdateSample(Mat sample, string info, double previewZoom = 4.0)
        {
            if (sample == null || sample.Empty())
            {
                StatusText = "取值为空";
                return;
            }

            var bitmap = ImageHelper.MatToBitmapSource(sample);
            _dispatcher.BeginInvoke(() =>
            {
                MinimapImage = bitmap;
                StatusText = info;
                PreviewZoom = previewZoom;
            });
        }
    }
}
