using TrustSP.Models.Dungeon;

namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>经验及甲硬币进本路线（唯一一条，关卡选择暂缓）。</summary>
    public static class ExperienceRoute
    {
        public const string Tag = "经验及甲硬币";

        public static DungeonRoute Build() => new(Tag, Tag,
        [
            DungeonSteps.ExplorationGuide,
            DungeonSteps.DungeonList,
            DungeonStep.At("Nte_ExperienceAndArmorCoin", 226, 134, 351, 198, "经验及甲硬币"),
            DungeonStep.At("Nte_ExperienceAndArmorCoin_Page", 334, 780, 476, 865, "经验及甲硬币页面", StepAction.Verify),
            DungeonSteps.GoCommon,
            DungeonStep.At("Nte_HoudiniMagicStage", 1539, 57, 1797, 138, "胡迪尼的魔术舞台"),
            DungeonSteps.Teleport,
        ]);
    }
}
