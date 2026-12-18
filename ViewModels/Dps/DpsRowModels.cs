namespace TrustSP.ViewModels.Dps;

/// <summary>
/// 榜单行模型。每次推送整表重建（角色≤8人、技能≤每角色几十条，成本可忽略），
/// 因此是只读快照，不需要 INotifyPropertyChanged。
/// </summary>
public sealed class DpsCharacterRowVm
{
    public int Rank { get; init; }
    public int CharId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Attribute { get; init; } = string.Empty;
    public string? AttributeIconPath { get; init; }
    public bool HasAttributeIcon => !string.IsNullOrEmpty(AttributeIconPath);

    public string? AvatarPath { get; init; }
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarPath);
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1];

    public long Damage { get; init; }
    public int Hits { get; init; }

    public string DamageText { get; init; } = string.Empty;
    public string AvgDamageText { get; init; } = string.Empty;
    public string DpsText { get; init; } = string.Empty;
    public string ShareText { get; init; } = string.Empty;

    /// <summary>行内占比条宽度比例（0~1，相对第一名的伤害）。</summary>
    public double BarRatio { get; init; }
}

public sealed class DpsSkillRowVm
{
    public int Rank { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Hits { get; init; }

    public string DamageText { get; init; } = string.Empty;
    public string DpsText { get; init; } = string.Empty;
    public string AvgDamageText { get; init; } = string.Empty;
    public string ShareText { get; init; } = string.Empty;

    /// <summary>行内占比条宽度比例（0~1，相对本角色第一技能）。</summary>
    public double BarRatio { get; init; }
}
