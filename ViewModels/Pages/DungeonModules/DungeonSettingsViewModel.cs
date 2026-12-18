using TrustSP.Models.TaskConfigs;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Pages.DungeonModules
{
    public sealed class DungeonSettingsViewModel
    {
        public AutoDungeonConfig Config { get; }

        public DungeonSettingsViewModel(IConfigService configService)
        {
            Config = configService.Load().Dungeon;
        }
    }
}
