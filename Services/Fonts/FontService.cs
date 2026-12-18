using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
// [字体] 必须保留：WinForms(UseWindowsForms)+ImplicitUsings 下 System.Drawing.FontFamily 会与 WPF 撞名
using FontFamily = System.Windows.Media.FontFamily;
using TrustSP.Models.Fonts;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Fonts
{
    /// <summary>
    /// 界面字体服务（逐文件版）：
    /// - UserData\Fonts 里每个 .ttf/.otf = 下拉框一个条目，显示名 = 文件名（不含扩展名）；
    /// - 无清单、无导入：把字体文件放进目录，重启程序即出现在列表；
    /// - 配置存 file.文件名；文件被删/改名时自动回退 内置MiSans → 系统默认。
    /// </summary>
    public class FontService : IFontService
    {
        private const string SystemFontId = "system";
        private const string BuiltinMiSansId = "builtin.misans";
        private const string BuiltinSerifId = "builtin.source-han-serif-sc";
        private const string FileIdPrefix = "file.";

        private static readonly (string Id, string FamilyPrefix)[] BuiltinMap =
        {
            (BuiltinMiSansId, "MiSans"),
            (BuiltinSerifId,  "Source Han Serif SC"),
        };

        // pack URI 兜底（与 App.xaml 已验证可用的写法一致）
        private static readonly Dictionary<string, (string Regular, string Semibold)> BuiltinPackUris = new()
        {
            [BuiltinMiSansId] = ("/Assets/Fonts/#MiSans", "/Assets/Fonts/#MiSans Semibold"),
            [BuiltinSerifId] = ("/Assets/Fonts/#Source Han Serif SC", "/Assets/Fonts/#Source Han Serif SC Medium"),
        };

        private const string SystemFallback = "Microsoft YaHei UI, Segoe UI";

        private static readonly CultureInfo EnUs = new("en-US");

        private readonly ILogService _logService;

        public string FontsDirectory { get; } =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "Fonts");

        private static string BuiltinDirectory =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Fonts");

        public FontService(ILogService logService)
        {
            _logService = logService;
            try { Directory.CreateDirectory(FontsDirectory); } catch { }
        }

        // ---------- 下拉框数据：每个文件一个条目 ----------

        public IReadOnlyList<UiFontInfo> GetFonts()
        {
            var list = new List<UiFontInfo>
            {
                new() { Id = SystemFontId,    DisplayName = "系统默认",                    IsBuiltin = true },
                new() { Id = BuiltinMiSansId, DisplayName = "MiSans（内置）",              IsBuiltin = true },
                new() { Id = BuiltinSerifId,  DisplayName = "Source Han Serif SC（内置）", IsBuiltin = true },
            };
            foreach (var path in EnumerateUserFontFiles())
            {
                list.Add(new UiFontInfo
                {
                    Id = FileIdPrefix + Path.GetFileName(path),
                    DisplayName = Path.GetFileNameWithoutExtension(path),
                    IsBuiltin = false,
                });
            }
            return list;
        }

        /// <summary>目录里所有 .ttf/.otf，按文件名排序。</summary>
        private List<string> EnumerateUserFontFiles()
        {
            try
            {
                if (!Directory.Exists(FontsDirectory)) return new List<string>();
                return Directory.EnumerateFiles(FontsDirectory, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f =>
                    {
                        var e = Path.GetExtension(f).ToLowerInvariant();
                        return e == ".ttf" || e == ".otf";
                    })
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                _logService.LogError($"[字体] 扫描字体目录失败: {ex.Message}");
                return new List<string>();
            }
        }

        private string? FindUserFile(string fileName) =>
            EnumerateUserFontFiles().FirstOrDefault(f =>
                string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));

        // ---------- 应用 ----------

        public string ApplyFont(string? fontId)
        {
            var (regular, semibold, actualId) = ResolveRefs(fontId);
            try
            {
                var res = Application.Current.Resources;
                res["AppFontRegular"] = new FontFamily(regular);
                res["AppFontSemibold"] = new FontFamily(semibold);
            }
            catch (Exception ex)
            {
                _logService.LogError($"[字体] 应用字体失败({actualId})，回退系统默认: {ex.Message}");
                var res = Application.Current.Resources;
                res["AppFontRegular"] = new FontFamily(SystemFallback);
                res["AppFontSemibold"] = new FontFamily(SystemFallback);
                actualId = SystemFontId;
            }
            return actualId;
        }

        private (string Regular, string Semibold, string ActualId) ResolveRefs(string? fontId)
        {
            fontId = string.IsNullOrWhiteSpace(fontId) ? SystemFontId : fontId.Trim();

            // ① UserData\Fonts 里的字体文件（ID = file.文件名）
            if (fontId.StartsWith(FileIdPrefix, StringComparison.Ordinal))
            {
                var fileName = fontId[FileIdPrefix.Length..];
                var path = FindUserFile(fileName);
                if (path != null)
                {
                    var family = ReadFamilyName(path);
                    if (!string.IsNullOrEmpty(family))
                    {
                        var fileRef = ToFileRef(path, family);
                        return (fileRef, fileRef, fontId); // 单文件同时充当 Regular 与 Semibold
                    }
                    _logService.LogError($"[字体] 无法读取字体内部信息({fileName})，回退内置 MiSans。");
                }
                else
                {
                    _logService.LogError($"[字体] 字体文件已不存在({fileName})，回退内置 MiSans。");
                }
                fontId = BuiltinMiSansId; // 落入内置分支
            }

            // ② 内置字体：先扫输出目录实体文件，扫不到用 pack URI 兜底
            if (fontId is BuiltinMiSansId or BuiltinSerifId)
            {
                var fam = FindBuiltinFamily(BuiltinMap.First(b => b.Id == fontId).FamilyPrefix);
                if (fam.HasValue)
                    return (fam.Value.Regular, fam.Value.Semibold ?? fam.Value.Regular, fontId);

                if (BuiltinPackUris.TryGetValue(fontId, out var pack))
                    return (pack.Regular, pack.Semibold, fontId);

                _logService.LogError($"[字体] 内置字体加载失败({fontId})，回退系统默认。");
            }

            // ③ 系统默认
            return (SystemFallback, SystemFallback, SystemFontId);
        }

        private static string ToFileRef(string path, string familyInFile) =>
            $"{new Uri(path, UriKind.Absolute).AbsoluteUri}#{familyInFile}";

        private string? ReadFamilyName(string path)
        {
            try
            {
                var gt = new System.Windows.Media.GlyphTypeface(new Uri(path, UriKind.Absolute));
                if (gt.FamilyNames.TryGetValue(EnUs, out var en)) return en;
                if (gt.FamilyNames.TryGetValue(CultureInfo.InvariantCulture, out var inv)) return inv;
                return gt.FamilyNames.Values.FirstOrDefault();
            }
            catch { return null; }
        }

        // ---------- 内置字体扫描（输出目录实体文件） ----------

        private (string Regular, string? Semibold)? FindBuiltinFamily(string familyPrefix)
        {
            var dir = BuiltinDirectory;
            if (!Directory.Exists(dir)) return null;

            string? regFile = null, regFam = null; int regBest = int.MaxValue;
            string? semiFile = null, semiFam = null; int semiBest = int.MaxValue;

            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".ttf" && ext != ".otf") continue;
                try
                {
                    var gt = new System.Windows.Media.GlyphTypeface(new Uri(file, UriKind.Absolute));
                    var fam = ReadFamilyName(file);
                    if (string.IsNullOrEmpty(fam) ||
                        !fam.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                    int w = gt.Weight.ToOpenTypeWeight();
                    if (w < 500)
                    {
                        int d = Math.Abs(w - 400);
                        if (d < regBest) { regBest = d; regFile = file; regFam = fam; }
                    }
                    else if (w <= 700)
                    {
                        int d = Math.Abs(w - 600);
                        if (d < semiBest) { semiBest = d; semiFile = file; semiFam = fam; }
                    }
                }
                catch { }
            }
            if (regFile == null) return null;
            return (ToFileRef(regFile, regFam!),
                    semiFile == null ? null : ToFileRef(semiFile, semiFam!));
        }


        public bool DeleteFont(string fontId)
        {
            if (string.IsNullOrEmpty(fontId) || !fontId.StartsWith(FileIdPrefix, StringComparison.Ordinal))
                return false; // 系统/内置字体不允许删

            var fileName = fontId[FileIdPrefix.Length..];
            var path = FindUserFile(fileName);
            if (path == null) return false;

            var full = Path.GetFullPath(path);
            var root = Path.GetFullPath(FontsDirectory);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false; // 安全兜底

            try
            {
                File.Delete(full);
                _logService.Log($"[字体] 已删除: {Path.GetFileName(path)}");
                return true;
            }
            catch (Exception ex)
            {
                _logService.LogError($"[字体] 删除失败({fileName}): {ex.Message}");
                return false;
            }
        }
    }
}
