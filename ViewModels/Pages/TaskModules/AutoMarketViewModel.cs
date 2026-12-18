using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoMarketViewModel : TaskModuleViewModelBase
    {
        public AutoMarketConfig Config { get; }

        public AutoMarketViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "福荫集市")
        {
            Config = BindConfig(c => c.Market, (main, cfg) => main.Market = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await Task.Delay(1000, token);
        }
    }
}
