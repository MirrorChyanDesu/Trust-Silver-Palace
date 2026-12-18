using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.Fonts
{
    /// <summary>设置页字体下拉框条目。</summary>
    public partial class UiFontInfo : ObservableObject
    {
        /// <summary>稳定 ID：system / builtin.misans / builtin.source-han-serif-sc / custom.xxxxxxxx</summary>
        public string Id { get; init; } = "system";

        /// <summary>下拉框显示名（自定义字体为读出的家族名）。</summary>
        [ObservableProperty] private string _displayName = "系统默认";

        /// <summary>内置字体（随程序发布，不可删除）。</summary>
        public bool IsBuiltin { get; init; }

        /// <summary>是否允许删除（仅自定义字体）。</summary>
        public bool CanDelete => !IsBuiltin;
    }
}
