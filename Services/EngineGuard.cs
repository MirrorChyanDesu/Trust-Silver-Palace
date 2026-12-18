using System;
using System.Linq;
using System.Reflection;
using System.Windows;

namespace TrustSP.Services
{
    /// <summary>
    /// 引擎就绪守卫（一行调用）：截图引擎没开 → 弹 StartErrorWindow 引导，返回 false。
    /// 启动前闸门：if (!EngineGuard.EnsureReady()) return;
    /// 运行中联动（不弹窗）：if (!EngineGuard.IsReady) return;
    ///
    /// 【单例弹窗】ShowGuide 全局只维护一个 StartErrorWindow 实例：
    ///   - 已存在 → 置顶 + 激活，不再新建（避免快捷键连按弹出一堆窗口）
    ///   - 不存在 → 新建后非模态 Show（避免 ShowDialog 阻塞调用线程导致死锁）
    /// </summary>
    public static class EngineGuard
    {
        private static Func<bool>? _probe;
        private static bool _probeResolved;
        private static AutomationService? _automation;

        /// <summary>当前显示中的引导窗（全局唯一）。</summary>
        private static Window? _guideWindow;

        /// <summary>就绪返回 true；未就绪弹窗引导并返回 false。</summary>
        public static bool EnsureReady()
        {
            var automation = ResolveAutomation();
            if (automation == null) { ShowGuide(); return false; }
            if (ProbeEngine(automation)) return true;
            ShowGuide();
            return false;
        }

        /// <summary>只探测不弹窗。引擎在跑 → true；没跑 → false；探测不到属性 → true（宁可不拦，不可误拦）。</summary>
        public static bool IsReady
        {
            get
            {
                var automation = ResolveAutomation();
                if (automation == null) return false;
                return ProbeEngine(automation);
            }
        }

        private static AutomationService? ResolveAutomation() =>
            _automation ??= (AutomationService?)App.ServiceProvider.GetService(typeof(AutomationService));

        private static bool ProbeEngine(AutomationService automation)
        {
            if (!_probeResolved)
            {
                _probe = FindBoolProbe(automation, automation.GetType());
                if (_probe == null)
                {
                    var log = App.ServiceProvider.GetService(typeof(TrustSP.Services.Interfaces.ILogService)) as TrustSP.Services.Interfaces.ILogService;
                    log?.LogWarning("[EngineGuard] 未在 AutomationService 上识别到引擎运行状态属性（含 run/captur/start 的 bool），守卫放行。");
                }
                _probeResolved = true;
            }
            return _probe?.Invoke() ?? true;
        }

        /// <summary>反射找“引擎是否在跑”的 bool 属性/字段：名字含 run / captur / start（忽略大小写），排除否定词。</summary>
        private static Func<bool>? FindBoolProbe(object automation, Type t)
        {
            var bad = new[] { "not", "stop", "cancel", "disable", "exit", "close", "error", "fail" };
            bool NameOk(string n) => (n.Contains("run", StringComparison.OrdinalIgnoreCase)
                                   || n.Contains("captur", StringComparison.OrdinalIgnoreCase)
                                   || n.Contains("start", StringComparison.OrdinalIgnoreCase))
                                   && !bad.Any(b => n.Contains(b, StringComparison.OrdinalIgnoreCase));

            var prop = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(p => p.PropertyType == typeof(bool) && p.CanRead && NameOk(p.Name));
            if (prop != null)
            {
                var pi = prop;
                return () => (bool)pi.GetValue(automation)!;
            }

            var field = t.GetFields(BindingFlags.Public | BindingFlags.Instance)
                         .FirstOrDefault(f => f.FieldType == typeof(bool) && NameOk(f.Name));
            if (field != null)
                return () => (bool)field.GetValue(automation)!;

            return null;
        }

        /// <summary>
        /// 弹「启动错误」引导窗（全局单例）。
        /// 已显示 → 只置顶激活；未显示 → 新建并非模态 Show。
        /// </summary>
        private static void ShowGuide()
        {
            var app = Application.Current;
            if (app == null) return;

            // 统一切到 UI 线程（快捷键回调在输入线程）
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(ShowGuide));
                return;
            }

            try
            {
                // 已存在：置顶激活，不重复创建
                if (_guideWindow != null && _guideWindow.IsVisible)
                {
                    if (_guideWindow.WindowState == WindowState.Minimized)
                        _guideWindow.WindowState = WindowState.Normal;

                    _guideWindow.Topmost = true;
                    _guideWindow.Activate();
                    _guideWindow.Focus();
                    // 稍后取消 topmost，避免长期压住其他窗口
                    var w = _guideWindow;
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { if (w != null) { w.Topmost = false; w.Activate(); } } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                    return;
                }

                // 无实例：新建
                var win = new TrustSP.Views.Windows.StartErrorWindow();
                if (app.MainWindow != null && !ReferenceEquals(app.MainWindow, win))
                {
                    win.Owner = app.MainWindow;
                }
                win.Topmost = true;
                win.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_guideWindow, win)) _guideWindow = null;
                };
                _guideWindow = win;
                win.Show();
                win.Activate();

                // 首次显示后取消 topmost
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { win.Topmost = false; } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch
            {
                // 兜底：单例同样约束，避免 MessageBox 重复轰炸
                if (_guideWindow == null || !_guideWindow.IsVisible)
                {
                    System.Windows.MessageBox.Show(
                        "截图引擎未启动，请先到「启动」页开启截图引擎。",
                        "启动错误",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Warning);
                }
            }
        }

        /// <summary>程序退出或显式关闭时清理单例引用。</summary>
        public static void CloseGuide()
        {
            var w = _guideWindow;
            _guideWindow = null;
            try { w?.Close(); } catch { }
        }

        /// <summary>外部（WindowService 等）强制显示引导窗，走同一套单例去重逻辑。</summary>
        public static void ForceShowGuide() => ShowGuide();
    }
}
