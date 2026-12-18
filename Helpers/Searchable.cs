using System.Windows;

namespace TrustSP.Helpers
{
    /// <summary>
    /// 搜索定位标记。写在功能所在的 XAML 元素上：helpers:Searchable.Id="组.名称"，
    /// 与 SearchCatalog 里同名 AnchorId 对应，点击搜索结果后滚动到该元素并高亮。
    /// </summary>
    public static class Searchable
    {
        public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached(
            "Id",
            typeof(string),
            typeof(Searchable),
            new PropertyMetadata(null));

        public static string? GetId(DependencyObject element) => (string?)element.GetValue(IdProperty);

        public static void SetId(DependencyObject element, string? value) => element.SetValue(IdProperty, value);
    }
}
