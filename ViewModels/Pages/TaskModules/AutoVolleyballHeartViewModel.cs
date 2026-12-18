using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.TaskModules
{
    public partial class AutoVolleyballHeartViewModel : TaskModuleViewModelBase
    {
        public AutoVolleyballHeartConfig Config { get; }

        public AutoVolleyballHeartViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService)
            : base(logService, configService, dispatcherService, laneCoordinator, "排球之心")
        {
            Config = BindConfig(c => c.VolleyballHeart, (main, cfg) => main.VolleyballHeart = cfg);
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await Task.Delay(1000, token);
        }
    }
}
