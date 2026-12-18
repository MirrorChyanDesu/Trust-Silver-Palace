using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoPilgrimageViewModel : TaskModuleViewModelBase
    {
        public AutoPilgrimageConfig Config { get; }

        public AutoPilgrimageViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "异象巡礼")
        {
            Config = BindConfig(c => c.Pilgrimage, (main, cfg) => main.Pilgrimage = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await Task.Delay(1000, token);
        }
    }
}
