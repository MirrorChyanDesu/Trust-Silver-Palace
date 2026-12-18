using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.Dungeon.Routes;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Dungeon;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.TaskModules;

namespace TrustSP.ViewModels.Pages.DungeonModules
{
    public sealed class HuntDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = HuntRoute.Targets;

        private readonly HuntDungeonFlow _flow;

        public HuntDungeonViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService, HuntDungeonFlow flow)
            : base(logService, configService, dispatcherService, laneCoordinator, "自动副本-异象追猎")
        {
            Config = BindConfig(c => c.Dungeon, (main, cfg) => main.Dungeon = cfg);
            _flow = flow;
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await _flow.RunAsync(token);
        }
    }
}
