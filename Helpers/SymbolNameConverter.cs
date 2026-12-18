using System;
using System.Globalization;
using System.Windows.Data;
using Wpf.Ui.Controls;

namespace TrustSP.Helpers
{
    /// <summary>把 SymbolRegular 枚举名转成枚举值；名字无效时回落到放大镜图标。</summary>
    public sealed class SymbolNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string name && Enum.TryParse(name, out SymbolRegular symbol) ? symbol : SymbolRegular.Search24;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
}
