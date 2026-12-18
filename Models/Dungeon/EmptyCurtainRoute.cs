namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>空幕进本路线（关卡选择暂缓，统一到"兔子洞"）。</summary>
    public static class EmptyCurtainRoute
    {
        public const string Tag = "空幕";

        public static DungeonRoute Build() => new(Tag, Tag,
        [
            DungeonSteps.ExplorationGuide,
            DungeonSteps.DungeonList,
            DungeonStep.At("Nte_EmptyCurtain", 999, 128, 1087, 193, "空幕"),
            DungeonStep.At("Nte_EmptyCurtain_Page", 417, 786, 516, 858, "空幕页面", StepAction.Verify),
            DungeonSteps.GoCommon,
            DungeonStep.At("Nte_RabbitHole", 1523, 62, 1654, 124, "兔子洞"),
            DungeonSteps.Teleport,
        ]);
    }
}
