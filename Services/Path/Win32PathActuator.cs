using TrustSP.Helpers;

namespace TrustSP.Services.Pathing
{
    /// <summary>真实执行器：走 Win32Input（SendInput），与宏回放同一注入层。</summary>
    public sealed class Win32PathActuator : IPathActuator
    {
        public void KeyDown(int vk) => Win32Input.KeyDown(vk);
        public void KeyUp(int vk) => Win32Input.KeyUp(vk);
        public void MouseMoveRelative(int dx, int dy) => Win32Input.MouseMoveRelative(dx, dy);
    }
}
