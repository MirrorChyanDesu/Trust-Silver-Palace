using System;
using TrustSP.Models;

namespace TrustSP.Services.Interfaces
{
    public interface IConfigService
    {
        AppConfig Load();
        void Save(AppConfig config);
        void Update(Action<AppConfig> mutateAction);
    }
}