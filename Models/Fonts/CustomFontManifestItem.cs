using System;

namespace TrustSP.Models.Fonts
{
    /// <summary>UserData\Fonts\fonts.json 中的一条自定义字体记录。</summary>
    public class CustomFontManifestItem
    {
        public string Id { get; set; } = "";            // custom.xxxxxxxx
        public string DisplayName { get; set; } = "";   // 下拉框显示名（= 家族名）
        public string FamilyName { get; set; } = "";    // 字体内部家族名（GlyphTypeface 读出）
        public string RegularFile { get; set; } = "";   // Regular 字重文件名（相对 FontsDirectory）
        public string SemiBoldFile { get; set; } = "";  // SemiBold/Medium 字重文件名
        public DateTime ImportedAt { get; set; }        // 导入时间
    }
}
