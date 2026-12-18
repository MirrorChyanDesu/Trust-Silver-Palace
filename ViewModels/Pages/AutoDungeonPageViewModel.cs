using TrustSP.ViewModels.Pages.DungeonModules;

namespace TrustSP.ViewModels.Pages
{
    public sealed class AutoDungeonPageViewModel
    {
        public DungeonSettingsViewModel Settings { get; }
        public ExperienceDungeonViewModel Experience { get; }
        public AbilityMaterialDungeonViewModel AbilityMaterial { get; }
        public ArcPlateDungeonViewModel ArcPlate { get; }
        public EmptyCurtainDungeonViewModel EmptyCurtain { get; }
        public PilgrimageDungeonViewModel Pilgrimage { get; }
        public HuntDungeonViewModel Hunt { get; }

        public AutoDungeonPageViewModel(
            DungeonSettingsViewModel settings,
            ExperienceDungeonViewModel experience,
            AbilityMaterialDungeonViewModel abilityMaterial,
            ArcPlateDungeonViewModel arcPlate,
            EmptyCurtainDungeonViewModel emptyCurtain,
            PilgrimageDungeonViewModel pilgrimage,
            HuntDungeonViewModel hunt)
        {
            Settings = settings;
            Experience = experience;
            AbilityMaterial = abilityMaterial;
            ArcPlate = arcPlate;
            EmptyCurtain = emptyCurtain;
            Pilgrimage = pilgrimage;
            Hunt = hunt;
        }
    }
}
