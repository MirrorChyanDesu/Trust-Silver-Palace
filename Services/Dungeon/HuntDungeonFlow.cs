using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dungeon
{
    /// <summary>异象追猎进本流程（薄壳）。BOSS 从配置 HuntTarget 读取。</summary>
    public sealed class HuntDungeonFlow : DungeonFlowBase
    {
        private readonly IConfigService _config;

        public HuntDungeonFlow(DungeonFlowEngine engine, IConfigService config) : base(engine)
            => _config = config;

        protected override DungeonRoute BuildRoute()
            => HuntRoute.Build(_config.Load().Dungeon.HuntTarget);
    }
}
