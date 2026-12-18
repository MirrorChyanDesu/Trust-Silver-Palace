using Microsoft.Win32;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Implementations
{
    /// <summary>
    /// 文件对话框服务实现。
    /// </summary>
    public class FileDialogService : IFileDialogService
    {
        // 记住上次「另存为」的目录(本次运行期间有效,全软件所有另存为共享)
        // 注意:没持久化,重启软件后重置为 null
        private static string? _lastSaveDir;

        /// <inheritdoc/>
        public string? PickSaveFile(string filter, string defaultName, string? initialDir = null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = filter,
                FileName = defaultName,
            };

            // 优先级:上次保存目录 > 调用方 initialDir > 系统默认
            // (反过来会让 _lastSaveDir 变成死代码:调用方大多传了非空 initialDir)
            if (!string.IsNullOrEmpty(_lastSaveDir) && System.IO.Directory.Exists(_lastSaveDir))
            {
                dialog.InitialDirectory = _lastSaveDir;
            }
            else if (!string.IsNullOrEmpty(initialDir))
            {
                dialog.InitialDirectory = initialDir;
            }

            if (dialog.ShowDialog() != true)
            {
                return null;
            }

            // 记录本次保存的目录,下次另存为默认定位到这里
            var dir = System.IO.Path.GetDirectoryName(dialog.FileName);
            if (!string.IsNullOrEmpty(dir))
            {
                _lastSaveDir = dir;
            }

            return dialog.FileName;
        }

        public string? PickOpenFile(string filter, string? initialDir = null)
        {
            var dialog = new OpenFileDialog
            {
                Filter = filter,
            };
            if (!string.IsNullOrEmpty(initialDir))
            {
                dialog.InitialDirectory = initialDir;
            }
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }
    }
}