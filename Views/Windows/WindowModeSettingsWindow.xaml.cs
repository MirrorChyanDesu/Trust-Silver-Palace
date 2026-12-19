using System;
using System.Windows;
using Wpf.Ui.Controls;

namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 「游戏窗口分辨率」行的设置弹窗：选择停止截图引擎 / 退出软件时是否还原游戏窗口。
    /// 选中即保存并生效（无确定按钮）。全局单例：重复打开只置顶不叠加。
    /// </summary>
    public partial class WindowModeSettingsWindow : FluentWindow
    {
        private static WindowModeSettingsWindow? _instance;
        private readonly Action<bool> _onChanged;
        // 回填初始值时会触发 Checked 事件，用标记避免把回填当成用户操作
        private bool _initializing = true;

        /// <param name="restoreOnStop">当前配置：true = 恢复窗口大小，false = 保持窗口大小。</param>
        /// <param name="onChanged">用户修改后的回调（参数为新值）。</param>
        public WindowModeSettingsWindow(bool restoreOnStop, Action<bool> onChanged)
        {
            InitializeComponent();
            _onChanged = onChanged;
            _initializing = true;
            RestoreRadio.IsChecked = restoreOnStop;
            KeepRadio.IsChecked = !restoreOnStop;
            _initializing = false;
            Closed += (_, _) => { if (_instance == this) _instance = null; };
        }

        public static void ShowInstance(bool restoreOnStop, Action<bool> onChanged)
        {
            if (_instance is { IsLoaded: true })
            {
                _instance.Activate();
                return;
            }
            _instance = new WindowModeSettingsWindow(restoreOnStop, onChanged);
            _instance.Show();
        }

        private void OnRestoreChecked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            _onChanged(true);
        }

        private void OnKeepChecked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            _onChanged(false);
        }
    }
}
