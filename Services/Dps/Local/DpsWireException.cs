namespace TrustSP.Services.Dps.Local
{
    /// <summary>
    /// 本地 DPS 解析内核的领域异常。DomainCode 用于日志定位和与旧 Core 的错误语义对齐。
    /// </summary>
    public sealed class DpsWireException : Exception
    {
        public string DomainCode { get; }

        public DpsWireException(string domainCode, string message) : base(message)
        {
            DomainCode = domainCode;
        }
    }
}
