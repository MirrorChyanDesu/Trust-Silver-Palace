using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Fishing
{
    public static class FishingLogTag
    {
        public static string Of(IInputRouter router) => $"[自动钓鱼][{router.CurrentDrive.ToConfigString()}]";
    }
}