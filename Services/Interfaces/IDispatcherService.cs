using System;

namespace TrustSP.Services.Interfaces
{
    public interface IDispatcherService
    {
        void Invoke(Action action);
        void BeginInvoke(Action action);
    }
}