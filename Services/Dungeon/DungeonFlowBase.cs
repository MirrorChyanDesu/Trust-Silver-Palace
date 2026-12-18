using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.Dungeon;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Dungeon
{
    /// <summary>
    /// 副本 Flow 薄基类：每个副本只提供自己的 <see cref="DungeonRoute"/>，
    /// 识别/点击/校验/滚动/传送全部委托给共用 <see cref="DungeonFlowEngine"/>。
    /// </summary>
    public abstract class DungeonFlowBase
    {
        protected readonly DungeonFlowEngine Engine;

        protected DungeonFlowBase(DungeonFlowEngine engine) => Engine = engine;

        /// <summary>由子类返回本副本本次要跑的路线。</summary>
        protected abstract DungeonRoute BuildRoute();

        public Task<bool> RunAsync(CancellationToken token) => Engine.RunAsync(BuildRoute(), token);
    }
}
