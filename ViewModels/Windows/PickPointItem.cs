using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace TrustSP.ViewModels
{
    /// <summary>取色表的一行（组号 / 逻辑坐标 / RGB / HSV / 灰度 / 偏色 / 色块）。</summary>
    public partial class PickPointItem : ObservableObject
    {
        public int Index { get; }

        [ObservableProperty] private bool _enabled;
        [ObservableProperty] private string _logical = "";
        [ObservableProperty] private string _rgbHex = "";
        [ObservableProperty] private string _hsvText = "";
        [ObservableProperty] private string _grayText = "";
        [ObservableProperty] private string _bias = "000000";
        [ObservableProperty] private Brush _swatch = Brushes.Black;

        public PickPointItem(int index) => Index = index;

        public void Fill(string logical, string rgbHex, string hsv, string gray, string bias, bool enabled)
        {
            Logical = logical;
            RgbHex = rgbHex;
            HsvText = hsv;
            GrayText = gray;
            Bias = bias;
            Enabled = enabled;
            try { Swatch = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + rgbHex)); } catch { }
        }

        public void Reset()
        {
            Logical = RgbHex = HsvText = GrayText = "";
            Bias = "000000";
            Enabled = false;
            Swatch = Brushes.Black;
        }
    }
}
