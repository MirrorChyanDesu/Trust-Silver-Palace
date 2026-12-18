using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Dungeon;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.TaskModules;

namespace TrustSP.ViewModels.Pages.DungeonModules
{
    public sealed class AbilityMaterialDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["小心鸽子", "扑克茶会", "惊喜派对", "心电感应", "越狱艺术"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        private readonly AbilityMaterialDungeonFlow _flow;

        public AbilityMaterialDungeonViewModel(IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, IConfigService configService, ILogService logService, AbilityMaterialDungeonFlow flow)
            : base(logService, configService, dispatcherService, laneCoordinator, "异能升级材料")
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
