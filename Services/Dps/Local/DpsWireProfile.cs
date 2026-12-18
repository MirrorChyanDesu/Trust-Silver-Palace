namespace TrustSP.Services.Dps.Local
{
    /// <summary>
    /// UE 复制包的 wire 布局常量。这些值是从实际游戏流量标定的协议事实（非代码），
    /// 游戏大版本更新后若布局变化，只需在此集中调整。
    /// </summary>
    internal sealed record DpsWireProfile(
        byte ComponentPrefix,
        uint Channel,
        uint FieldUpperExclusive,
        uint RequestIndex,
        uint SettlementIndex)
    {
        // 已验证的 PlayerController wire 布局。component_prefix 需随游戏版本实际流量标定；
        // 当前线上版本主流 prefix 为 25，保留 20/28 作为历史兼容。
        public static readonly DpsWireProfile Prefix20 = new(20, 3, 219, 100, 142);
        public static readonly DpsWireProfile Prefix25 = new(25, 3, 219, 100, 142);
        public static readonly DpsWireProfile Prefix28 = new(28, 3, 219, 100, 142);

        public static readonly IReadOnlyList<DpsWireProfile> All = new[] { Prefix20, Prefix25, Prefix28 };

        public bool IsValid =>
            ComponentPrefix < 64 &&
            FieldUpperExclusive >= 2 && FieldUpperExclusive <= 65536 &&
            RequestIndex < FieldUpperExclusive &&
            SettlementIndex < FieldUpperExclusive &&
            RequestIndex != SettlementIndex;
    }
}
