using System;
using System.Globalization;
using System.Windows.Data;

namespace TrustSP.Helpers
{
    public class TransConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (parameter is string key) return TranslationService.Instance[key];

            return value is string v ? TranslationService.Instance[v] : value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
