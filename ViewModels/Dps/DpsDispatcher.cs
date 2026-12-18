using System.Windows;
using System.Windows.Threading;

namespace TrustSP.ViewModels.Dps;

/// <summary>引擎事件可能在后台线程触发，统一切回 UI 线程。</summary>
internal static class DpsDispatcher
{
    public static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Background, action);
    }
}
