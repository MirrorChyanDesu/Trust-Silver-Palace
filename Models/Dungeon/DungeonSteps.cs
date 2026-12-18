namespace TrustSP.Models.Dungeon
{
    /// <summary>所有进本路线共用的前置步骤（图集键 + ROI 唯一，数据来自用户标注清单）。</summary>
    public static class DungeonSteps
    {
        /// <summary>F1 打开探索指南后，只做定位、不点击，日志"找到了探索指南界面"。</summary>
        public static DungeonStep ExplorationGuide =>
            DungeonStep.At("Nte_ExplorationGuide", 103, 28, 265, 93, "探索指南界面", StepAction.Verify);

        /// <summary>副本列表——所有副本都必须先点它才会出现副本入口。</summary>
        public static DungeonStep DungeonList =>
            DungeonStep.At("Nte_DungeonList", 73, 572, 131, 637, "副本列表");

        /// <summary>材料本共用的"前往"按钮（经验/异能/弧盘/空幕四副本同一位置）。</summary>
        public static DungeonStep GoCommon =>
            DungeonStep.At("Nte_Go", 1677, 275, 1805, 347, "前往");

        /// <summary>关卡选定后的统一"传送"按钮。</summary>
        public static DungeonStep Teleport =>
            DungeonStep.At("Nte_Teleport", 1583, 928, 1707, 984, "传送", StepAction.Teleport);

        /// <summary>异象巡礼入口（副本列表页）。</summary>
        public static DungeonStep PilgrimageEntry =>
            DungeonStep.At("Nte_AnomalyPilgrimage", 1207, 120, 1335, 189, "异象巡礼");

        /// <summary>异象巡礼认证页——只校验，不点击。</summary>
        public static DungeonStep PilgrimageVerify =>
            DungeonStep.At("Nte_AnomalyPilgrimage_Page", 376, 785, 565, 856, "异象巡礼页面", StepAction.Verify);

        /// <summary>异象追猎入口（副本列表页）。</summary>
        public static DungeonStep HuntEntry =>
            DungeonStep.At("Nte_AnomalyHunt", 1681, 120, 1814, 198, "异象追猎");

        /// <summary>异象追猎认证页——只校验，不点击。</summary>
        public static DungeonStep HuntVerify =>
            DungeonStep.At("Nte_AnomalyHunt_Page", 810, 272, 870, 336, "异象追猎页面", StepAction.Verify);
    }
}
