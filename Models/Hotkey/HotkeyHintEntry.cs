namespace TrustSP.Models
{
    /// <summary>
    /// 快捷键遮罩提示里的一行：功能名 + 当前绑定的按键。
    /// </summary>
    public sealed record HotkeyHintEntry(string Name, string Key);
}
