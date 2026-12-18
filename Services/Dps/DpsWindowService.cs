using System.Linq;
using System.Windows;
using TrustSP.Services.Interfaces;
using TrustSP.ViewModels.Dps;
using TrustSP.Views.Windows;

namespace TrustSP.Services.Dps
{
    /// <summary>
    /// DPS 窗口生命周期：同进程独立窗口（不嵌入主项目页面）。
    /// 主程序退出 → 进程结束 → 窗口自然关闭；主窗口真关闭时通过 owner.Closed 兜底同步关闭。
    /// </summary>
    public sealed class DpsWindowService : IDpsWindowService
    {
        private readonly DpsWindowViewModel _vm;

        public DpsWindowService(DpsWindowViewModel vm)
        {
            _vm = vm;
        }

        public void ShowDpsAnalyzer()
        {
            var app = Application.Current;
            if (app == null) return;

            // 防重复打开：已存在则激活
            var existing = app.Windows.OfType<DpsAnalyzerWindow>().FirstOrDefault();
            if (existing != null)
            {
                existing.Activate();
                return;
            }

            _vm.OnWindowShown();

            var win = new DpsAnalyzerWindow { DataContext = _vm };

            // Owner 绑主窗口：主窗口真关闭时 DPS 窗口跟着关
            if (app.MainWindow is { IsLoaded: true } owner && !ReferenceEquals(owner, win))
            {
                win.Owner = owner;
                owner.Closed += (_, _) => win.Close();
            }

            win.Closed += (_, _) => _vm.OnWindowClosed();
            win.Show();
        }
    }
}
