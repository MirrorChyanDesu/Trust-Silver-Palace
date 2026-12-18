using System;
using System.Windows;

namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 「任务已暂停」置顶提示（鼠标被持续抢走后弹出）。
    /// 外观照抄 StartErrorWindow：同一个 titlelogo.ico / titlelogo.png、同一套标题栏与"朕已阅"按钮。
    /// 全局单例：已显示时只更新任务名并置顶激活，避免连续触发弹出一堆窗口。
    /// </summary>
    public partial class TaskPausedWindow : Wpf.Ui.Controls.FluentWindow
    {
        private static TaskPausedWindow? _current;

        public TaskPausedWindow() : this("当前") { }

        public TaskPausedWindow(string taskNames, bool autoResume = true)
        {
            InitializeComponent();
            TaskNameText.Text = $"{taskNames}任务已暂停";
            HintText.Text = autoResume
                ? "你持续抢走鼠标控制权，任务已暂停\n回到游戏后会自动继续"
                : "你持续抢走鼠标控制权，任务已暂停\n请重新启用该任务";

            // 无 Owner（主窗未就绪/已隐藏）时 CenterOwner 会退化成屏幕左上角，这里兜底居中
            Loaded += (_, _) =>
            {
                if (Owner == null)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + (wa.Height - ActualHeight) / 2;
                }
            };
        }

        /// <summary>
        /// 从任意线程弹「xx任务已暂停」。单例：已存在则更新文案 + 置顶激活。
        /// </summary>
        public static void ShowFor(string taskNames, bool autoResume = true)
        {
            var app = Application.Current;
            if (app == null) return;

            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(() => ShowFor(taskNames, autoResume)));
                return;
            }

            try
            {
                if (_current != null && _current.IsVisible)
                {
                    _current.TaskNameText.Text = $"{taskNames}任务已暂停";
                    _current.HintText.Text = autoResume
                        ? "你持续抢走鼠标控制权，任务已暂停\n回到游戏后会自动继续"
                        : "你持续抢走鼠标控制权，任务已暂停\n请重新启用该任务";
                    if (_current.WindowState == WindowState.Minimized)
                        _current.WindowState = WindowState.Normal;
                    _current.Topmost = true;
                    _current.Activate();
                    _current.Focus();
                    return;
                }

                var win = new TaskPausedWindow(taskNames, autoResume);
                if (app.MainWindow != null && !ReferenceEquals(app.MainWindow, win))
                    win.Owner = app.MainWindow;

                win.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_current, win)) _current = null;
                };
                _current = win;
                win.Topmost = true;
                win.Show();
                win.Activate();
            }
            catch
            {
                // 弹窗失败不影响主流程：任务已经暂停，日志里已有记录
            }
        }

        private void Acknowledge_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>游戏回到前台、任务已自动继续时，关掉还挂着的提示窗（避免"已暂停"字样一直留在屏幕上）。</summary>
        public static void CloseIfOpen()
        {
            var app = Application.Current;
            if (app == null) return;

            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(CloseIfOpen));
                return;
            }

            try { _current?.Close(); } catch { }
        }
    }
}
