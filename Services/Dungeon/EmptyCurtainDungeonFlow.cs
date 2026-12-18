using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;

namespace TrustSP.Services.Dungeon
{
    /// <summary>空幕进本流程（薄壳）。</summary>
    public sealed class EmptyCurtainDungeonFlow : DungeonFlowBase
    {
        public EmptyCurtainDungeonFlow(DungeonFlowEngine engine) : base(engine) { }
        protected override DungeonRoute BuildRoute() => EmptyCurtainRoute.Build();
    }
}
