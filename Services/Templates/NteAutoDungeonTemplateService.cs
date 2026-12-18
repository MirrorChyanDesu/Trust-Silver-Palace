using TrustSP.Services.Interfaces;

namespace TrustSP.Services
{
    /// <summary>
    /// 自动副本图集（Assets\Nte_AutoDungeon）：探索指南 / 副本列表 / 各副本入口 / 前往 / 关卡 / 传送。
    /// 图集键名与 Assets\Nte_AutoDungeon\Nte_AutoDungeon.json 一致（相对路径，基类按 BaseDirectory 解析）。
    /// </summary>
    public sealed class NteAutoDungeonTemplateService : SpriteAtlasTemplateServiceBase
    {
        public NteAutoDungeonTemplateService(ILogService logService)
            : base("Nte_AutoDungeon", "自动副本图集", logService) { }
    }
}
