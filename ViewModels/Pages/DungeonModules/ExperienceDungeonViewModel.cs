using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Dungeon;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.TaskModules;

namespace TrustSP.ViewModels.Pages.DungeonModules
{
    public sealed class ExperienceDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["合订本", "万花筒", "硬币记"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        private readonly ExperienceDungeonFlow _flow;

        public ExperienceDungeonViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService, ExperienceDungeonFlow flow)
            : base(logService, configService, dispatcherService, laneCoordinator, "经验及甲硬币")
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
