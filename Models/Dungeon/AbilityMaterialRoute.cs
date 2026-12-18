namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>异能升级材料进本路线（关卡选择暂缓，统一到"胡迪尼的诡计舞台"）。</summary>
    public static class AbilityMaterialRoute
    {
        public const string Tag = "异能升级材料";

        public static DungeonRoute Build() => new(Tag, Tag,
        [
            DungeonSteps.ExplorationGuide,
            DungeonSteps.DungeonList,
            DungeonStep.At("Nte_EsperUpgradeMaterial", 461, 122, 574, 203, "异能升级材料"),
            DungeonStep.At("Nte_EsperUpgradeMaterial_Page", 330, 768, 486, 861, "异能升级材料页面", StepAction.Verify),
            DungeonSteps.GoCommon,
            DungeonStep.At("Nte_HoudiniTrickStage", 1537, 72, 1792, 133, "胡迪尼的诡计舞台"),
            DungeonSteps.Teleport,
        ]);
    }
}
