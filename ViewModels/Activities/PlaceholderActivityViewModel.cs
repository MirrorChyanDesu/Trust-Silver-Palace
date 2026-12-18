using TrustSP.Services.Activities;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Activities
{
    /// <summary>占位活动页 VM：继承同一基类，Start 只会提示开发中。</summary>
    public class PlaceholderActivityViewModel : ActivityViewModelBase
    {
        public string DisplayName { get; }

        public PlaceholderActivityViewModel(PlaceholderActivityService service, string displayName, ILogService log, IDispatcherService dispatcher)
            : base(service, log, dispatcher)
        {
            DisplayName = displayName;
        }
    }
}
