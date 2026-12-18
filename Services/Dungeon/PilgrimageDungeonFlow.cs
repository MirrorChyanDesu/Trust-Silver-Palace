using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dungeon
{
    /// <summary>异象巡礼进本流程（薄壳）。BOSS 从配置 PilgrimageTarget 读取。</summary>
    public sealed class PilgrimageDungeonFlow : DungeonFlowBase
    {
        private readonly IConfigService _config;

        public PilgrimageDungeonFlow(DungeonFlowEngine engine, IConfigService config) : base(engine)
            => _config = config;

        protected override DungeonRoute BuildRoute()
            => PilgrimageRoute.Build(_config.Load().Dungeon.PilgrimageTarget);
    }
}
