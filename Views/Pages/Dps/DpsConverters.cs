using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TrustSP.Views.Pages.Dps
{
    /// <summary>占比条宽度 = 容器实际宽度 × 比例（多值绑定：ActualWidth + Ratio）。</summary>
    public sealed class RatioWidthConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2
                || values[0] is not double width
                || values[1] is not double ratio)
            {
                return 0d;
            }
            return System.Math.Max(0, width * System.Math.Clamp(ratio, 0, 1));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>bool → Visibility 的反向转换（true → Collapsed）。</summary>
    public sealed class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Image.Source 安全绑定：null / 空字符串 → DependencyProperty.UnsetValue。
    /// WPF 收到 UnsetValue 会跳过赋值，不再用 ImageSourceConverter 转换 null，
    /// 从而消除 "Cannot convert '&lt;null&gt;' to ImageSource" 的 Data Error 23 刷屏。
    /// 头像走 HasAvatar 隐藏，AttributeIcon 走 HasAttributeIcon 隐藏，二者都靠 Visibility。
    /// </summary>
    public sealed class NullToUnsetConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is null or "" ? DependencyProperty.UnsetValue : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>名次 → 行内占比条渐变色（金/品红/蓝/绿，其余灰）。</summary>
    public sealed class RankBrushConverter : IValueConverter
    {
        private static readonly (System.Windows.Media.Color From, System.Windows.Media.Color To)[] Palette =
        {
            (System.Windows.Media.Color.FromRgb(0xE7, 0xC2, 0x5A), System.Windows.Media.Color.FromRgb(0x8A, 0x64, 0x20)), // 1 金
            (System.Windows.Media.Color.FromRgb(0xE8, 0x79, 0xF9), System.Windows.Media.Color.FromRgb(0xA2, 0x1C, 0xAF)), // 2 品红
            (System.Windows.Media.Color.FromRgb(0x60, 0xA5, 0xFA), System.Windows.Media.Color.FromRgb(0x1D, 0x4E, 0xD8)), // 3 蓝
            (System.Windows.Media.Color.FromRgb(0x4A, 0xDE, 0x80), System.Windows.Media.Color.FromRgb(0x15, 0x80, 0x3D)), // 4 绿
        };

        private static readonly System.Windows.Media.LinearGradientBrush Fallback = Create(
            System.Windows.Media.Color.FromRgb(0x3A, 0x42, 0x50),
            System.Windows.Media.Color.FromRgb(0x26, 0x2C, 0x37));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int rank && rank >= 1 && rank <= Palette.Length)
            {
                var (from, to) = Palette[rank - 1];
                return Create(from, to);
            }
            return Fallback;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        private static System.Windows.Media.LinearGradientBrush Create(
            System.Windows.Media.Color from, System.Windows.Media.Color to)
        {
            var brush = new System.Windows.Media.LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0.5),
                EndPoint = new System.Windows.Point(1, 0.5),
                GradientStops =
                {
                    new System.Windows.Media.GradientStop(from, 0),
                    new System.Windows.Media.GradientStop(to, 1),
                },
            };
            brush.Freeze();
            return brush;
        }
    }
}
