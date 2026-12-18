using System.Windows.Input;
using TrustSP.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace TrustSP.Views
{
    /// <summary>
    /// 图像编辑器窗口 —— 快捷键部分：空格临时平移、Ctrl+Z/Y 撤销重做、Ctrl+J 新建图层、
    /// Ctrl+V 粘贴剪贴板图片为新图层（图集画布）、Ctrl+T 剪裁、Ctrl+D 取消选区、
    /// Del 按画布分流、X 交换颜色、方向键微调选区。
    /// </summary>
    public partial class ImageEditorWindow
    {
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 空格:临时手掌平移画布(松开后恢复原光标)
            //  修复:键盘自动重复会在按住期间反复触发 KeyDown,
            // 旧代码每次都重新备份,第二次起备份的就是 Hand 本身 → 松开后永远卡在✋。
            // 加 !_spaceDown 守卫:只在"首次按下"时备份并切换光标。
            if (e.Key == Key.Space)
            {
                if (!_spaceDown)
                {
                    _spaceDown = true;
                    _cursorBackup = EditorEventGrid.Cursor;
                    EditorEventGrid.Cursor = System.Windows.Input.Cursors.Hand;
                }
                e.Handled = true;
                return;
            }
            // Ctrl+J:图集画布 → 新建图层
            else if (e.Key == Key.J && Keyboard.Modifiers == ModifierKeys.Control && Vm != null && Vm.IsAtlasCanvas && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                Vm.NewLayerCommand.Execute(null);
                e.Handled = true;
                return;
            }
            // Ctrl+V:图集画布 → 剪贴板图片粘贴为新图层;输入框内不拦截(正常粘贴文本)
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Vm != null && Vm.IsAtlasCanvas && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                Vm.PasteImageToLayerCommand.Execute(null);
                e.Handled = true;
                return;
            }
            // Ctrl+Y / Ctrl+Shift+Z:重做;输入框内不拦截(要先于 Ctrl+Z 判断,避免被普通 Ctrl+Z 抢走)
            else if (Vm != null && e.OriginalSource is not System.Windows.Controls.TextBox && ((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) || (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))))
            {
                if (Vm.CanRedo)
                {
                    Vm.RedoCommand.Execute(null);
                    e.Handled = true;
                }
            }
            // Ctrl+Z:撤销;输入框内不拦截(交给 TextBox 自己的撤销)
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && Vm != null && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                if (Vm.CanUndo)
                {
                    Vm.UndoCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.T && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Vm != null && !Vm.IsAtlasCanvas)
            {
                // Ctrl+T 自动裁剪：仅游戏画布
                Vm.AutoCropCommand.Execute(null);
                e.Handled = true;
            }
            // Ctrl+D:取消选区(两种画布都可);焦点在输入框时不响应
            else if (e.Key == Key.D && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Vm != null && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                Vm.ClearSelCommand.Execute(null);
                e.Handled = true;
            }
            // Del：图集画布=删除图层；游戏画布有选区=删除选区（填充背景色）；焦点在输入框时不响应
            else if (e.Key == Key.Delete && Vm != null && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                if (Vm.IsAtlasCanvas)
                {
                    Vm.DeleteLayerCommand.Execute(null);
                    e.Handled = true;
                }
                else if (Vm.HasSelection)
                {
                    Vm.DeleteSelectedCommand.Execute(null);
                    e.Handled = true;
                }
            }
            // X:交换前景色/背景色(PS 同款);焦点在输入框时不响应
            else if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.None && Vm != null && e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                Vm.SwapColorsCommand.Execute(null);
                e.Handled = true;
            }
            // 方向键微调选区:移动 1px;Shift+方向键=调整大小;两种画布都可
            else if (Vm != null && Vm.SelRectPx is { } r && r.Width > 0 && e.OriginalSource is not System.Windows.Controls.TextBox && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                bool resize = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                switch (e.Key)
                {
                    case Key.Left: Vm.NudgeSelection(-1, 0, resize); break;
                    case Key.Right: Vm.NudgeSelection(1, 0, resize); break;
                    case Key.Up: Vm.NudgeSelection(0, -1, resize); break;
                    case Key.Down: Vm.NudgeSelection(0, 1, resize); break;
                }
                e.Handled = true; // 防止 ScrollViewer 抢方向键去滚动
            }
        }

        private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                _spaceDown = false;
                if (!_panning && _cursorBackup != null)
                {
                    EditorEventGrid.Cursor = _cursorBackup;
                    _cursorBackup = null;
                }
                e.Handled = true;
            }
        }
    }
}
