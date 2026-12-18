namespace TrustSP.Services.Dps.LocalV2
{
    /// <summary>
    /// 由真实抓包标定的当前游戏版本 wire 布局（协议事实，不是代码）。
    /// 游戏大版本更新后若字段号/偏移变化，只需改这里，或由 DpsLayoutProbe 自动标定。
    /// 标定样本：UDP/UDP.pcapng，服务器 43.143.158.89:30514，283 组请求/结算全部配对。
    /// </summary>
    internal sealed record DpsWireLayout(
        byte ComponentPrefix,
        uint Channel,
        uint FieldUpperExclusive,
        uint RequestIndex,
        uint SettlementIndex,
        byte NetfightTag,
        int HpByteOffset,
        int DamageByteOffset)
    {
        /// <summary>当前版本：prefix 13、请求 101、结算 146、netfight tag 7、HP@52、伤害@81。</summary>
        public static readonly DpsWireLayout Current = new(
            ComponentPrefix: 13,
            Channel: 3,
            FieldUpperExclusive: 219,
            RequestIndex: 101,
            SettlementIndex: 146,
            NetfightTag: 7,
            HpByteOffset: 52,
            DamageByteOffset: 81);

        public bool IsValid =>
            ComponentPrefix < 64 &&
            FieldUpperExclusive >= 2 && FieldUpperExclusive <= 65536 &&
            RequestIndex < FieldUpperExclusive &&
            SettlementIndex < FieldUpperExclusive &&
            RequestIndex != SettlementIndex &&
            HpByteOffset >= 0 && DamageByteOffset >= 0;
    }

    /// <summary>一条已确认的连接（本地/服务器地址端口 + prefix）。</summary>
    internal sealed record DpsFlowKey(
        string Local, string Remote, ushort LocalPort, ushort RemotePort, byte Prefix);
}
