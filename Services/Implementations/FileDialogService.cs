using System.Drawing;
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

        public string? PickOpenFile(string filter, string? initialDir = null, string? title = null)
        {
            var dialog = new OpenFileDialog
            {
                Filter = filter,
            };
            if (!string.IsNullOrEmpty(title)) dialog.Title = title;
            if (!string.IsNullOrEmpty(initialDir))
            {
                dialog.InitialDirectory = initialDir;
            }
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public string? PickFolder(string description, string? initialDir = null)
        {
            // 目录不存在时 FolderBrowserDialog 仍会显示一个无效的选中项，所以先校验再回退到系统“图片”目录
            string selected = !string.IsNullOrEmpty(initialDir) && System.IO.Directory.Exists(initialDir)
                ? initialDir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = description,
                ShowNewFolderButton = true,
                SelectedPath = selected,
            };
            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        public string? PickColor(string currentHex)
        {
            using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
            try
            {
                dialog.Color = ColorTranslator.FromHtml(currentHex);
            }
            catch { }

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
            return $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        }
    }
}