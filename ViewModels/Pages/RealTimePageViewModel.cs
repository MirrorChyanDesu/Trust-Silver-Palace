using CommunityToolkit.Mvvm.ComponentModel;
using TrustSP.Models;
using TrustSP.Services.AutoStory;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages
{
    /// <summary>
    /// 实时触发页 ViewModel（自动剧情 / 自动战斗）。
    /// 自动剧情开关持久化到 AppConfig.AutoStoryEnabled，切换时同步启停 AutoStoryService；
    /// 自动战斗暂为占位标签，待后续编写。
    /// </summary>
    public partial class RealTimePageViewModel : ObservableObject
    {
        private readonly AutoStoryService _autoStory;
        private readonly AppConfig _config;
        private bool _isInitializing;

        [ObservableProperty] private bool _autoStoryEnabled;

        public RealTimePageViewModel(IConfigService configService, AutoStoryService autoStory)
        {
            _autoStory = autoStory;
            _config = configService.Load();

            _isInitializing = true;
            AutoStoryEnabled = _config.AutoStoryEnabled;
            _isInitializing = false;
        }

        partial void OnAutoStoryEnabledChanged(bool value)
        {
            if (_isInitializing) return;

            _config.AutoStoryEnabled = value;   // ConfigService 监听 AppConfig 变化，自动防抖落盘
            if (value) _autoStory.Start();
            else _autoStory.Stop();
        }
    }
}