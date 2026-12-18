using System;
using System.Windows.Threading;

namespace TrustSP.Services.Interfaces
{
    public interface IDispatcherService
    {
        void Invoke(Action action);
        void BeginInvoke(Action action);

        /// <summary>
        /// 当前线程是否就是界面线程（或没有界面应用）。为 true 时可直接操作界面属性，无需再投递。
        /// </summary>
        // 用于“在界面线程就立即执行、否则异步投递”的写法，避免调用方为了判断而直接去拿 Dispatcher
        bool CheckAccess();

        /// <summary>
        /// 在界面线程上执行并带回返回值。
        /// </summary>
        /// <typeparam name="T">回调的返回值类型。</typeparam>
        /// <param name="func">要执行的回调。</param>
        /// <returns>回调的返回值；应用正在关闭、无法投递时返回 default。</returns>
        // 没有“带回返回值”的重载时，需要“先到界面线程判断再决定”的调用方只能直接拿 Dispatcher.Invoke，
        // 这正是任务模块守护恢复入口原先的做法
        T? Invoke<T>(Func<T> func);

        /// <summary>
        /// 以指定优先级把动作排到界面线程。
        /// </summary>
        /// <param name="action">要执行的动作。</param>
        /// <param name="priority">
        /// 高频刷新图片的调用方用 Render，避免和布局争抢；其它情况用默认的 Normal。
        /// 不提供这个重载时，调用方只能绕过本服务直接拿 Application.Current.Dispatcher，等于回到不可测试的老路。
        /// </param>
        void BeginInvoke(Action action, DispatcherPriority priority);
    }
}