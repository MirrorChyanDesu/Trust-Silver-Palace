using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace TrustSP.ViewModels
{
    /// <summary>编辑器工具类型。</summary>
    public enum EditorTool { Move, MoveSelection, Rect, MagicWand, Brush, Fill, Circle, Pick }

    /// <summary>颜色列表项（HEX + 色块）。</summary>
    public partial class EditorColorItem : ObservableObject
    {
        public string Hex { get; }

        [ObservableProperty] private Brush _swatch;

        public EditorColorItem(string hex)
        {
            Hex = hex;
            try
            {
                _swatch = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
            }
            catch
            {
                _swatch = Brushes.Black;
            }
        }
    }
}
