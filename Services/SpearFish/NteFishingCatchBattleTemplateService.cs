using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Templates;   

/// <summary>
/// 捕鱼小游戏按钮图集（Assets\Nte_FishingCatchBattle）：
/// Nte_StartFishing / Nte_Harpoon / Nte_FishingNet / Nte_Torpedo / Nte_ClickBlank / Nte_Fishing / FishPondEmpty。
/// 基类负责读 png+json、按 json 的 x/y/w/h 切块、MatchAny(frame, roi, name) 匹配。
/// </summary>
public sealed class NteFishingCatchBattleTemplateService : SpriteAtlasTemplateServiceBase
{
    public NteFishingCatchBattleTemplateService(ILogService logService)
        : base("Nte_FishingCatchBattle", "捕鱼小游戏", logService) { }
}
