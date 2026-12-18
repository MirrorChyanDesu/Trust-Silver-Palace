namespace TrustSP.Models.Dps;

/// <summary>
/// 网卡下拉选项。ToString 返回友好名称，
/// 避免任何未设 DisplayMemberPath 的控件显示类型名。
/// </summary>
public sealed class DpsDeviceOption
{
    /// <summary>网卡内部名（传给引擎用）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>界面显示名。</summary>
    public string DisplayName { get; init; } = string.Empty;

    public override string ToString() => string.IsNullOrEmpty(DisplayName) ? Name : DisplayName;
}
