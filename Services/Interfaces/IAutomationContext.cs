using System;

namespace TrustSP.Services.Interfaces
{
    public interface IAutomationContext
    {
        IntPtr CurrentHwnd { get; }
    }
}