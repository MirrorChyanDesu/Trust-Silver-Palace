namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>弧盘突破材料进本路线（关卡选择暂缓，统一到"泡影罐头工厂"）。</summary>
    public static class ArcPlateRoute
    {
        public const string Tag = "弧盘突破材料";

        public static DungeonRoute Build() => new(Tag, Tag,
        [
            DungeonSteps.ExplorationGuide,
            DungeonSteps.DungeonList,
            DungeonStep.At("Nte_ArcDiscBreakthroughMaterial", 704, 138, 784, 183, "弧盘突破材料"),
            DungeonStep.At("Nte_ArcDiscBreakthroughMaterial_Page", 334, 778, 433, 852, "弧盘突破材料页面", StepAction.Verify),
            DungeonSteps.GoCommon,
            DungeonStep.At("Nte_BubbleShadowCannery", 1542, 76, 1733, 131, "泡影罐头工厂"),
            DungeonSteps.Teleport,
        ]);
    }
}
