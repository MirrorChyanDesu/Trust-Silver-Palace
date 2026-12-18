using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.Dungeon.Routes;
using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Dungeon;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Pages.TaskModules;

namespace TrustSP.ViewModels.Pages.DungeonModules
{
    public sealed class PilgrimageDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = PilgrimageRoute.Targets;

        private readonly PilgrimageDungeonFlow _flow;

        public PilgrimageDungeonViewModel(IConfigService configService, ILogService logService, PilgrimageDungeonFlow flow)
            : base(logService, configService, "自动副本-异象巡礼")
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
