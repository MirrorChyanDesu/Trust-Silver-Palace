namespace TrustSP.Services.Pathing
{
    /// <summary>PathPlayer 的输出执行器。抽象出来以便 Fake 测试——闭环逻辑不直接碰 Win32。</summary>
    public interface IPathActuator
    {
        /// <summary>按住某键（VK 码）。</summary>
        void KeyDown(int vk);

        /// <summary>松开某键。</summary>
        void KeyUp(int vk);

        /// <summary>相对移动鼠标（计数）。</summary>
        void MouseMoveRelative(int dx, int dy);
    }
}
