using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace TrustSP.Views.Pages.Dps;

public partial class DpsRiskView : UserControl
{
    public DpsRiskView()
    {
        InitializeComponent();
    }

    /// <summary>打开 Npcap 官网（纯 UI 行为，无业务逻辑）。</summary>
    private void OnNpcapLinkClick(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 打开浏览器失败时忽略
        }
        e.Handled = true;
    }
}
