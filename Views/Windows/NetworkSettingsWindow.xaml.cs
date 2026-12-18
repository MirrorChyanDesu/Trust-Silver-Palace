using System.Windows;
using TrustSP.ViewModels.Windows;
using Wpf.Ui.Controls;
namespace TrustSP.Views.Windows
{
    /// <summary>
    /// 网卡设置弹窗（非模态 + 全局单例，对齐 StartErrorWindow 的做法）：
    /// 用户可去安装 Npcap 后回来点「重新检测」；重复打开只置顶不叠加。
    /// </summary>
    public partial class NetworkSettingsWindow : FluentWindow
    {
        private static NetworkSettingsWindow? _instance;
        public NetworkSettingsWindow(NetworkSettingsViewModel vm)
        {
            InitializeComponent();
            DataContext = vm;
            vm.CloseRequested += Close;
            Closed += (_, _) => { if (_instance == this) _instance = null; };
        }
        public static void ShowInstance(NetworkSettingsViewModel vm)
        {
            if (_instance is { IsLoaded: true })
            {
                _instance.Activate();
                return;
            }
            _instance = new NetworkSettingsWindow(vm);
            _instance.Show();
        }
    }
}
