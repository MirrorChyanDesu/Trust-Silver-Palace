using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.TaskConfigs
{
    public partial class AutoPawConfig : ObservableObject
    {
        [ObservableProperty] private bool _isEnabled = false;
    }
}