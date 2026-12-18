using System;
using Wpf.Ui.Controls;

namespace TrustSP.Views.Windows   // ← 以你文件里现有的 namespace 为准
{
    public partial class JsEditorWindow : FluentWindow
    {
        public JsEditorWindow(object viewModel)
        {
            InitializeComponent();
            DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        }
    }
}
