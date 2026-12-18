using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    public class ClipboardService : IClipboardService
    {
        public bool SetText(string text)
        {
            return ClipboardHelper.SetText(text);
        }
    }
}