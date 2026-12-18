using System;
using System.Threading;
using System.Threading.Tasks;

namespace TrustSP.Services.Interfaces
{
    /// <summary>字体包下载服务：从 GitHub 下载 zip 并自动解压到字体目录。</summary>
    public interface IFontDownloadService
    {
        /// <summary>下载并解压，返回解压出的字体文件数量。progress 报告 0~100。</summary>
        Task<int> DownloadAndExtractAsync(IProgress<double>? progress, CancellationToken cancellationToken);
    }
}
