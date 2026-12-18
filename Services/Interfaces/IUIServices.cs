using System.Threading.Tasks;

namespace TrustSP.Services.Interfaces
{
    /// <summary>
    /// 通用对话框服务。
    /// </summary>
    public interface IDialogService
    {
        /// <summary>
        /// 显示信息提示对话框。
        /// </summary>
        /// <param name="title">标题。</param>
        /// <param name="content">内容。</param>
        Task ShowInfoAsync(string title, string content);

        /// <summary>
        /// 显示确认对话框。
        /// </summary>
        /// <param name="title">标题。</param>
        /// <param name="content">内容。</param>
        /// <returns>true 表示用户点击了确认，false 表示取消或关闭。</returns>
        Task<bool> ShowConfirmAsync(string title, string content);

        /// <summary>
        /// 显示网卡设置 / Npcap 安装引导弹窗（非模态，重复调用只置顶）。
        /// </summary>
        Task ShowNetworkSettingsAsync();
    }

    /// <summary>
    /// 文件对话框服务。
    /// </summary>
    public interface IFileDialogService
    {
        /// <summary>
        /// 弹出保存文件对话框。
        /// </summary>
        /// <param name="filter">文件筛选器。</param>
        /// <param name="defaultName">默认文件名。</param>
        /// <param name="initialDir">初始目录，为 null 或空时使用系统默认目录。</param>
        /// <returns>用户选择的完整文件路径；取消则返回 null。</returns>
        // initialDir 参数  可选，供 DispatcherPageViewModel 导出分组时不强制指定目录使用；
        string? PickSaveFile(string filter, string defaultName, string? initialDir = null);

        /// <summary>
        /// 弹出打开文件对话框。
        /// </summary>
        /// <param name="filter">文件筛选器。</param>
        /// <param name="initialDir">初始目录，为 null 或空时使用系统默认目录。</param>
        /// <param name="title">对话框标题，为 null 时使用系统默认标题。</param>
        /// <returns>用户选择的完整文件路径；取消则返回 null。</returns>
        // PickOpenFile，供 DispatcherPageViewModel 导入分组使用，
        // 避免 ViewModel 直接引用 Microsoft.Win32.OpenFileDialog
        string? PickOpenFile(string filter, string? initialDir = null, string? title = null);

        /// <summary>
        /// 弹出选择文件夹对话框。
        /// </summary>
        /// <param name="description">对话框里的说明文字。</param>
        /// <param name="initialDir">初始目录，为 null 或无效时使用系统“图片”目录。</param>
        /// <returns>用户选择的文件夹路径；取消则返回 null。</returns>
        // 选目录原先散落在各 VM 里直接 new WinForms 的 FolderBrowserDialog，
        // 统一收口后 VM 不再引用 System.Windows.Forms，无界面环境也能替换成假的实现做测试
        string? PickFolder(string description, string? initialDir = null);

        /// <summary>
        /// 弹出取色对话框。
        /// </summary>
        /// <param name="currentHex">打开时预选的颜色（如 #FFFFFF），解析失败则以系统默认色打开。</param>
        /// <returns>用户选中的颜色（#RRGGBB 格式）；取消则返回 null。</returns>
        string? PickColor(string currentHex);
    }

    /// <summary>
    /// 系统外壳服务。
    /// </summary>
    public interface IShellService
    {
        /// <summary>
        /// 用资源管理器打开指定文件夹。
        /// </summary>
        /// <param name="path">文件夹路径。</param>
        void OpenFolder(string path);
    }
}