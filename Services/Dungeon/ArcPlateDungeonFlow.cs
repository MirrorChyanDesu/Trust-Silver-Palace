using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;

namespace TrustSP.Services.Dungeon
{
    /// <summary>弧盘突破材料进本流程（薄壳）。</summary>
    public sealed class ArcPlateDungeonFlow : DungeonFlowBase
    {
        public ArcPlateDungeonFlow(DungeonFlowEngine engine) : base(engine) { }
        protected override DungeonRoute BuildRoute() => ArcPlateRoute.Build();
    }
}
