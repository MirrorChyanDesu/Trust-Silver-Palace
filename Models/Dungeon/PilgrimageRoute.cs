using System;
using System.Linq;

namespace TrustSP.Models.Dungeon.Routes
{
    /// <summary>
    /// 异象巡礼进本路线：入口 → 认证页 → 指定BOSS → BOSS专属"前往" → BOSS_ICO → 传送。
    /// 墨菲克斯/阿拉克涅/讨债人/贵腐巢母四个BOSS归属于异象巡礼（非追猎）。
    /// </summary>
    public static class PilgrimageRoute
    {
        public const string Tag = "异象巡礼";

        private sealed record Boss(string Name, string EntryKey, int Ex1, int Ey1, int Ex2, int Ey2,
            int Gx1, int Gy1, int Gx2, int Gy2, string IcoKey, int Ix1, int Iy1, int Ix2, int Iy2,
            ScrollDirection Scroll = ScrollDirection.None);

        private static readonly Boss[] Bosses =
        [
            new("墨菲克斯",           "Nte_MoFeiKeSi",           814, 363,  950, 423, 1710, 335, 1784, 376, "Nte_MoFeiKeSi_Ico",           1421,  94, 1525, 177),
            new("永不谢幕的阿拉克涅", "Nte_NeverEndingArachne",  817, 519, 1054, 570, 1690, 476, 1794, 539, "Nte_NeverEndingArachne_ICO", 1414,  80, 1526, 170),
            new("讨债人",             "Nte_DebtCollector",       820, 677,  904, 725, 1714, 644, 1790, 687, "Nte_DebtCollector_ICO",       1429,  88, 1521, 167),
            // 贵腐巢母在列表下方，需向下滚动才出现；原标注 ROI 49x51 小于模板 100x24 导致 -3 无法比较，
            // 这里把搜索区扩到能容纳模板并覆盖滚动后的位置。
            new("贵腐巢母",           "Nte_NobleRotBroodmother", 800, 600, 1100, 900, 1709, 742, 1799, 803, "Nte_NobleRotBroodmother_ICO", 1426,  99, 1507, 166, ScrollDirection.Down),
        ];

        public static string[] Targets => Bosses.Select(b => b.Name).ToArray();

        public static DungeonRoute Build(string target)
        {
            var boss = Bosses.FirstOrDefault(b => b.Name == target) ?? Bosses[0];
            return new DungeonRoute(Tag, Tag,
            [
                DungeonSteps.ExplorationGuide,
                DungeonSteps.DungeonList,
                DungeonSteps.PilgrimageEntry,
                DungeonSteps.PilgrimageVerify,
                DungeonStep.At(boss.EntryKey, boss.Ex1, boss.Ey1, boss.Ex2, boss.Ey2, boss.Name, scroll: boss.Scroll),
                DungeonStep.At("Nte_Go", boss.Gx1, boss.Gy1, boss.Gx2, boss.Gy2, "前往"),
                // ICO 只是"选中该 BOSS"的图标，点击它不等于传送；真正的传送由末尾统一的 Nte_Teleport 完成
                DungeonStep.At(boss.IcoKey, boss.Ix1, boss.Iy1, boss.Ix2, boss.Iy2, boss.Name),
                DungeonSteps.Teleport,
            ]);
        }
    }
}
