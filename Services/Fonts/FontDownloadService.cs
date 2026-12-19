using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Fonts
{
    /// <summary>从 GitHub Release 下载字体包 zip，SHA256 校验后解压到 UserData\Fonts（只保留 ttf/otf）。
    /// 全部使用新旧 .NET 通用的 API 写法，兼容 .NET Framework 4.x 与 .NET 6/8。</summary>
    public class FontDownloadService : IFontDownloadService
    {
        // GitHub Release 资产直链（releases/download/...），不是 releases/tag/... 网页链接
        private const string DownloadUrl =
            "https://github.com/TrustNTE/Trust-Silver-Palace/releases/download/Fonts_v0.0.01/fonts_V0.0.1.zip";

        // 字体包 SHA256（下载后校验；以后更新字体包时同步改这里）
        private const string ExpectedSha256 =
            "56d614f2ad3f6cc3288eeb76142e640fdbec34fa5641edee6b6ee1cc13a31460";

        private readonly IFontService _fontService;
        private readonly ILogService _logService;

        public FontDownloadService(IFontService fontService, ILogService logService)
        {
            _fontService = fontService;
            _logService = logService;
        }

        public async Task<int> DownloadAndExtractAsync(IProgress<double>? progress, CancellationToken cancellationToken)
        {
            string tempZip = Path.Combine(Path.GetTempPath(), "TrustSP_FontPack.zip");
            try
            {
                using var http = new HttpClient();
                http.Timeout = Timeout.InfiniteTimeSpan;
                http.DefaultRequestHeaders.UserAgent.ParseAdd("TrustSP-FontDownloader");

                // 连接阶段最多等 15 秒（用限时取消令牌替代新版才有的 ConnectTimeout 属性）
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));

                using var resp = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, connectCts.Token);
                resp.EnsureSuccessStatusCode();

                long? total = resp.Content.Headers.ContentLength;
                using var httpStream = await resp.Content.ReadAsStreamAsync();
                using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920);

                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await httpStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, read, cancellationToken);
                    received += read;
                    if (total.HasValue && total.Value > 0)
                        progress?.Report(received * 100.0 / total.Value);
                }
                progress?.Report(100);

                // ---------- SHA256 校验：对不上就报错，不解压 ----------
                string actualHash = ComputeSha256Hex(tempZip);
                if (!string.Equals(actualHash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    _logService.LogError("[字体] 字体包校验失败。期望 " + ExpectedSha256 + "，实际 " + actualHash);
                    throw new InvalidDataException(
                        "字体包 SHA256 校验失败，文件可能损坏或已被替换。\n期望: " + ExpectedSha256 + "\n实际: " + actualHash);
                }
                _logService.Log("[字体] 字体包校验通过 (" + actualHash.Substring(0, 16) + "...)");
                _logService.Log("[字体] SHA256 完整值: " + actualHash);

                // ---------- 解压：只留 ttf/otf，平铺到字体目录根 ----------
                return await Task.Run(() =>
                {
                    Directory.CreateDirectory(_fontService.FontsDirectory);
                    using var archive = ZipFile.OpenRead(tempZip);
                    int count = 0;
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // 目录条目跳过
                        var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
                        if (ext != ".ttf" && ext != ".otf") continue;
                        var destPath = Path.Combine(_fontService.FontsDirectory, entry.Name); // 只取文件名，天然防路径穿越
                        entry.ExtractToFile(destPath, true); // 位置传参：新旧 .NET 的参数名不同，位置传参两边都能编
                        count++;
                    }
                    _logService.Log("[字体] 字体包解压完成，共 " + count + " 个字体文件。");
                    return count;
                }, cancellationToken);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        /// <summary>计算文件 SHA256 并转小写十六进制（新旧 .NET 通用写法）。</summary>
        private static string ComputeSha256Hex(string filePath)
        {
            using var sha = SHA256.Create();
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] hash = sha.ComputeHash(stream);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
