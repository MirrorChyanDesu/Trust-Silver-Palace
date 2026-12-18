using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrustSP.Helpers.Presentation;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    public partial class JsScriptPage : UserControl
    {
        private TrustSP.Views.Windows.JsEditorWindow? _editorWindow;

        public JsScriptPage(JsScriptViewModel viewModel)
        {
            InitializeComponent();
            // 注入编辑器 VM：页面自身的「📄 文档」按钮与独立编辑器窗口共用它。
            // 修复此前 DataContext 为 null 导致「打开编辑器」抛 ArgumentNullException、
            // 且页面按钮 Binding 全部失效的问题。
            DataContext = viewModel;
            ForeignList.ItemsSource = AiMod.Models.Where(m => m.Region == "国外").ToList();
            ChinaList.ItemsSource = AiMod.Models.Where(m => m.Region == "国内").ToList();
        }

        // AI 卡片 → 详情弹窗
        private async void OnAiCardClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AiInfo ai)
                await AiMod.ShowAsync(ai);
        }

        // 复制 API 文档
        private async void OnCopyDocClick(object sender, RoutedEventArgs e)
            => await ApiDoc.CopyToClipboardAsync();

        // 打开独立编辑器窗口（非模态；已开则聚焦，不开第二个）
        private void OnOpenEditorClick(object sender, RoutedEventArgs e)
        {
            if (_editorWindow != null && _editorWindow.IsLoaded)
            {
                _editorWindow.Activate();
                return;
            }
            var editor = new TrustSP.Views.Windows.JsEditorWindow(DataContext!)
            {
                Owner = Window.GetWindow(this)
            };
            editor.Closed += (_, _) => _editorWindow = null;   // 关闭后释放引用，下次点重新建窗
            _editorWindow = editor;
            editor.Show();
        }
    }
}