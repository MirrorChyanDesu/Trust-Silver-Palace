using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoPawViewModel : TaskModuleViewModelBase
    {
        public AutoPawConfig Config { get; }

        public AutoPawViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "自动粉爪")
        {
            Config = BindConfig(c => c.Paw, (main, cfg) => main.Paw = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await Task.Delay(1000, token);
        }
    }
}
