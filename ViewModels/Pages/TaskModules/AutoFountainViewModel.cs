using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoFountainViewModel : TaskModuleViewModelBase
    {
        public AutoFountainConfig Config { get; }

        public AutoFountainViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "喷泉签到")
        {
            Config = BindConfig(c => c.Fountain, (main, cfg) => main.Fountain = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await Task.Delay(1000, token);
        }
    }
}
