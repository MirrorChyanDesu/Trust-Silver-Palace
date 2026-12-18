using System.Linq;

namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>
    /// 异象追猎进本路线：入口 → 认证页 → 指定BOSS → BOSS专属"前往" → BOSS_ICO → 传送。
    /// 前 4 个 BOSS 直接在列表上；海囚/囿巢鸟/斑蝶要按住鼠标把列表往上拖才露出来
    /// （该列表不吃滚轮，必须用 Scroll=DragDown 拖拽，滚轮无效）。
    /// 斑蝶清单里 json 名笔误写成 Nte_Hunt_HaiQiu，按图集实际键 Nte_Hunt_BanDie 修正。
    /// </summary>
    public static class HuntRoute
    {
        public const string Tag = "异象追猎";

        private sealed record Boss(string Name, string EntryKey, int Ex1, int Ey1, int Ex2, int Ey2,
            int Gx1, int Gy1, int Gx2, int Gy2, string IcoKey, int Ix1, int Iy1, int Ix2, int Iy2,
            ScrollDirection Scroll = ScrollDirection.None);

        private static readonly Boss[] Bosses =
        [
            new("音霸魔王", "Nte_Hunt_YinBaMoWang", 511, 300, 661, 350, 1602, 270, 1704, 318, "Nte_Hunt_YinBaMoWang_ICO", 1404,  70, 1528, 196),
            new("无首铁驭", "Nte_Hunt_WuShouTieYu", 512, 457, 661, 521, 1607, 435, 1694, 480, "Nte_Hunt_WuShouTieYu_ICO", 1415,  89, 1522, 180),
            new("塞润尼缇", "Nte_Hunt_SaiRunNiTi",  514, 618, 651, 675, 1602, 583, 1714, 641, "Nte_Hunt_SaiRunNiTi_ICO", 1398,  73, 1533, 203),
            new("黑之书",   "Nte_Hunt_HeiZhiShu",   536, 774, 653, 837, 1606, 740, 1689, 810, "Nte_Hunt_HeiZhiShu_ICO",  1410,  81, 1528, 195),
            new("海囚",     "Nte_Hunt_HaiQiu",      573, 512, 674, 587, 1607, 481, 1689, 548, "Nte_Hunt_HaiQiu_ICO",     1404,  73, 1530, 190, ScrollDirection.DragDown),
            new("囿巢鸟",   "Nte_Hunt_YouChaoNiao", 537, 680, 679, 748, 1609, 654, 1697, 712, "Nte_Hunt_YouChaoNiao_ICO",1403,  71, 1529, 193, ScrollDirection.DragDown),
            new("斑蝶",     "Nte_Hunt_BanDie",      559, 837, 663, 898, 1610, 817, 1706, 867, "Nte_Hunt_BanDie_ICO",     1403,  75, 1528, 188, ScrollDirection.DragDown),
        ];

        public static string[] Targets => Bosses.Select(b => b.Name).ToArray();

        public static DungeonRoute Build(string target)
        {
            var boss = Bosses.FirstOrDefault(b => b.Name == target) ?? Bosses[0];
            return new DungeonRoute(Tag, Tag,
            [
                DungeonSteps.ExplorationGuide,
                DungeonSteps.DungeonList,
                DungeonSteps.HuntEntry,
                DungeonSteps.HuntVerify,
                DungeonStep.At(boss.EntryKey, boss.Ex1, boss.Ey1, boss.Ex2, boss.Ey2, boss.Name, scroll: boss.Scroll),
                DungeonStep.At("Nte_Go", boss.Gx1, boss.Gy1, boss.Gx2, boss.Gy2, "前往"),
                // ICO 只是"选中该 BOSS"的图标，点击它不等于传送；真正的传送由末尾统一的 Nte_Teleport 完成
                DungeonStep.At(boss.IcoKey, boss.Ix1, boss.Iy1, boss.Ix2, boss.Iy2, boss.Name),
                DungeonSteps.Teleport,
            ]);
        }
    }
}
