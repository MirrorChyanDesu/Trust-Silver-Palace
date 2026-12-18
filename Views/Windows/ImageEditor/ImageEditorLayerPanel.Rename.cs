using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TrustSP.Models.Toolkit;
using TrustSP.ViewModels;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace TrustSP.Views.Windows.ImageEditor
{
    /// <summary>
    /// 图层面板 —— 图层内联重命名（PS 同款）：
    /// 双击图层 → 图层名原地变输入框；Enter = 确认，Esc = 取消，点别处（失焦）= 确认。
    /// 名字校验（空/重名）走 VM 的 TryRenameLayer，错误显示在状态栏。
    /// </summary>
    public partial class ImageEditorLayerPanel
    {
        private EditorLayer? _inlineEditing; // 正在内联编辑的图层（防失焦重入）

        private void LayerList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 双击在可见性 CheckBox 上 → 不进入编辑
            if (FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null) return;
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item?.DataContext is not EditorLayer layer) return;
            var tb = FindDescendant<TextBox>(item);
            if (tb == null) return;
            _inlineEditing = layer;
            var txt = FindDescendant<TextBlock>(item);
            if (txt != null) txt.Visibility = Visibility.Collapsed;
            tb.Visibility = Visibility.Visible;
            tb.Text = layer.Name;
            tb.Focus();
            tb.SelectAll(); // PS 同款：全选，直接输入即覆盖
            e.Handled = true;
        }

        private void NameEdit_KeyDown(object sender, KeyEventArgs e)
        {
            var tb = (TextBox)sender;
            if (e.Key == Key.Enter)
            {
                CommitInlineRename(tb);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                EndInlineRename(tb); // 取消：不改名，直接收起
                e.Handled = true;
            }
        }

        private void NameEdit_LostFocus(object sender, RoutedEventArgs e) => CommitInlineRename((TextBox)sender);

        private void CommitInlineRename(TextBox tb)
        {
            if (_inlineEditing == null) return; // 已结束（失焦会二次触发，靠这个挡住）
            var vm = DataContext as ScreenshotEditorViewModel; // UserControl 的 DataContext 就是 VM
            string? err = vm?.TryRenameLayer(_inlineEditing, tb.Text);
            if (err != null && vm != null) vm.StatusText = err; // 空名/重名 → 状态栏提示，名字保持原样
            EndInlineRename(tb);
        }

        private void EndInlineRename(TextBox tb)
        {
            _inlineEditing = null; // 先清标记再收起输入框（收起会引发 LostFocus，需靠标记挡住重入）
            tb.Visibility = Visibility.Collapsed;
            var item = FindAncestor<ListBoxItem>(tb);
            var txt = item == null ? null : FindDescendant<TextBlock>(item);
            if (txt != null) txt.Visibility = Visibility.Visible;
        }

        private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
        {
            while (d != null && d is not T) d = VisualTreeHelper.GetParent(d);
            return d as T;
        }

        private static T? FindDescendant<T>(DependencyObject d) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is T t) return t;
                var r = FindDescendant<T>(child);
                if (r != null) return r;
            }
            return null;
        }
    }
}
