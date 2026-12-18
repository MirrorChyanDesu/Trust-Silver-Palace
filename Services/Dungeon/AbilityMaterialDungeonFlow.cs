using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;

namespace TrustSP.Services.Dungeon
{
    /// <summary>异能升级材料进本流程（薄壳）。</summary>
    public sealed class AbilityMaterialDungeonFlow : DungeonFlowBase
    {
        public AbilityMaterialDungeonFlow(DungeonFlowEngine engine) : base(engine) { }
        protected override DungeonRoute BuildRoute() => AbilityMaterialRoute.Build();
    }
}
