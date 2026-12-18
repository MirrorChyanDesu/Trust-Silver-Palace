using System;
using System.Windows;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    /// <summary>
    /// 界面线程调度服务。所有 ViewModel 切换到界面线程都应经过这里，
    /// 这样 VM 不依赖 Application.Current，可以在没有 WPF 应用的环境里被测试。
    /// </summary>
    public class DispatcherService : IDispatcherService
    {
        private readonly ILogService _log;

        public DispatcherService(ILogService log)
        {
            _log = log;
        }

        private static System.Windows.Threading.Dispatcher? Dispatcher => Application.Current?.Dispatcher;

        public bool CheckAccess()
        {
            var d = Dispatcher;
            return d == null || d.CheckAccess();
        }

        public void Invoke(Action action) => Core(action, synchronous: true, System.Windows.Threading.DispatcherPriority.Normal);

        public void BeginInvoke(Action action) => BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Normal);

        public void BeginInvoke(Action action, System.Windows.Threading.DispatcherPriority priority)
            => Core(action, synchronous: false, priority);

        public T? Invoke<T>(Func<T> func)
        {
            T? result = default;
            Core(() => result = func(), synchronous: true, System.Windows.Threading.DispatcherPriority.Normal);
            return result;
        }

        private void Core(Action action, bool synchronous, System.Windows.Threading.DispatcherPriority priority)
        {
            var d = Dispatcher;

            // 没有界面应用（单元测试、无界面宿主）时直接在当前线程执行。
            // 原先这里是“什么都不做”，被派发的业务逻辑会在测试里凭空消失，断言不到又查不出原因。
            if (d == null)
            {
                RunSafely(action);
                return;
            }

            // 应用正在关闭时界面线程已不再处理队列，此时再投递只会抛异常或永远不执行，直接放弃
            if (d.HasShutdownStarted || d.HasShutdownFinished) return;

            if (d.CheckAccess())
            {
                RunSafely(action);
                return;
            }

            try
            {
                if (synchronous) d.Invoke(action); else d.BeginInvoke(action, priority);
            }
            catch (TaskCanceledException) { }
            catch (OperationCanceledException) { }
            // 只放过“应用正在关闭”导致的取消；业务代码自身抛出的异常必须落日志，
            // 原先这里 catch (Exception) {} 会把它一并吞掉，界面某个功能坏了却查不到任何线索
            catch (Exception ex)
            {
                _log.LogError($"[界面线程] 同步执行界面操作时出错：{ex.GetType().Name}: {ex.Message}");
            }
        }

        // 界面线程上的回调抛异常会直接冒泡成未处理的界面异常并中断整个应用，
        // 这里兜住并记录，保证一个功能出错不影响其它功能继续运行
        private void RunSafely(Action action)
        {
            try { action(); }
            catch (Exception ex) { _log.LogError($"[界面线程] 界面操作出错：{ex.GetType().Name}: {ex.Message}"); }
        }
    }
}
