using System;
using System.Threading.Tasks;
using TrustSP.Helpers.Presentation;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Windows;
using TrustSP.Views.Windows;

namespace TrustSP.Services.Implementations
{
    public class DialogService : IDialogService
    {
        private readonly IConfigService _configService;
        private readonly ILogService _logService;

        public DialogService(IConfigService configService, ILogService logService)
        {
            _configService = configService;
            _logService = logService;
        }

        public async Task ShowInfoAsync(string title, string content)
        {
            await UiMessageBox.InfoAsync(title, content, okText: "确定");
        }

        public async Task<bool> ShowConfirmAsync(string title, string content)
        {
            return await UiMessageBox.ConfirmAsync(title, content, confirmText: "确定", cancelText: "取消");
        }

        public Task ShowNetworkSettingsAsync()
        {
            NetworkSettingsWindow.ShowInstance(new NetworkSettingsViewModel(_configService, _logService));
            return Task.CompletedTask;
        }
    }
}
