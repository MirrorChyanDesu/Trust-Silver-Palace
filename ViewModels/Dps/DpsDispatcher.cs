using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Dps;

/// <summary>
/// 引擎事件可能在后台线程触发，统一切回界面线程。
/// 调度服务由各个 DPS 窗口 VM 注入后传入：本类不再自己去找 Application.Current，
/// 这样 DPS 的 VM 在没有界面应用的环境里也能用假的调度服务跑通刷新逻辑。
/// </summary>
internal static class DpsDispatcher
{
    public static void Run(IDispatcherService ui, Action action)
    {
        // 已在界面线程就直接执行，省去一次排队；否则低优先级异步投递，不与界面布局争抢
        if (ui.CheckAccess())
        {
            action();
            return;
        }
        ui.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);
    }
}
