using System.Collections.Generic;
using TrustSP.Models.Fonts;

namespace TrustSP.Services.Interfaces
{
    /// <summary>界面字体服务：UserData\Fonts 目录逐文件列出 / 全局切换 / 删除。</summary>
    public interface IFontService
    {
        /// <summary>自定义字体存放目录（UserData\Fonts）。</summary>
        string FontsDirectory { get; }

        /// <summary>下拉框数据源：系统默认 + 内置 + 目录里的每个字体文件。</summary>
        IReadOnlyList<UiFontInfo> GetFonts();

        /// <summary>按字体 ID 应用到全局资源 AppFontRegular / AppFontSemibold，返回实际生效的 ID。</summary>
        string ApplyFont(string? fontId);

        /// <summary>删除目录里的一个字体文件（系统/内置字体返回 false）。</summary>
        bool DeleteFont(string fontId);
    }
}
