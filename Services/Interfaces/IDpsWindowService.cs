namespace TrustSP.Services.Interfaces
{
    /// <summary>
    /// DPS 独立窗口服务：窗口生命周期（防重复打开、Owner 绑定主窗口、跟随主窗口关闭）。
    /// </summary>
    public interface IDpsWindowService
    {
        /// <summary>显示 DPS 分析窗口；已打开则激活置前。</summary>
        void ShowDpsAnalyzer();
    }
}
