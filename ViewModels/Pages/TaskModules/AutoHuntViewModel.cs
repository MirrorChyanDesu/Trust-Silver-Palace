using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoHuntViewModel : TaskModuleViewModelBase
    {
        public AutoHuntConfig Config { get; }

        public AutoHuntViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "异象追猎")
        {
            Config = BindConfig(c => c.Hunt, (main, cfg) => main.Hunt = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 异象追猎业务逻辑
            await Task.Delay(1000, token);
        }
    }
}
