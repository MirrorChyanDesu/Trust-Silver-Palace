using System.Diagnostics;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    public class ShellService : IShellService
    {
        public void OpenFolder(string path)
        {
            Process.Start("explorer.exe", path);
        }
    }
}