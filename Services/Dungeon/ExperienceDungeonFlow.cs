using OpenCvSharp;
using System.Linq;
using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;

namespace TrustSP.Services.Dungeon
{
    /// <summary>经验及甲硬币进本流程（薄壳，逻辑在 DungeonFlowEngine）。</summary>
    public sealed class ExperienceDungeonFlow : DungeonFlowBase
    {
        public ExperienceDungeonFlow(DungeonFlowEngine engine) : base(engine) { }

        protected override DungeonRoute BuildRoute() => ExperienceRoute.Build();

        // ---- 兼容旧单测的静态成员（数据已迁到 M 层，这里仅转出）----
        public static DungeonStep[] DungeonSteps => ExperienceRoute.Build().Steps.ToArray();

        public static (int X, int Y) ClickCenter(Rect hit) => DungeonFlowEngine.ClickCenter(hit);
    }
}
