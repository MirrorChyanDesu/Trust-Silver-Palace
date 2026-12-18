using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TrustSP.Models.Search;
using TrustSP.Services.Interfaces;
using TrustSP.Views;
using TrustSP.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using Brush = System.Windows.Media.Brush;
using ListBox = System.Windows.Controls.ListBox;
using SystemColors = System.Windows.SystemColors;
using TreeViewItem = System.Windows.Controls.TreeViewItem;

namespace TrustSP.Helpers.Presentation
{
    /// <summary>
    /// 搜索跳转（纯视图职责）：条目 → 导航到页面 → 展开所在的折叠卡片 / 列表项 → 滚动到该功能 → 高亮约 1.5 秒。
    /// 同时负责把侧栏菜单树转成搜索条目，保证侧栏新增页面后自动可搜索。
    /// </summary>
    public static class SearchNavigator
    {
        private const string ToolkitGroupTag = "ToolkitGroup";
        private static readonly TimeSpan HighlightDuration = TimeSpan.FromMilliseconds(1500);
        private static readonly Dictionary<Type, PropertyInfo?> IsExpandedProperties = new();

        // ─────────── 侧栏菜单 → 搜索条目 ───────────

        public static void RegisterNavigationSource(ISearchService search, NavigationView navigation)
        {
            if (search == null || navigation == null) return;
            search.RegisterSource(() => FromNavigation(navigation).ToList());
        }

        public static IEnumerable<SearchEntry> FromNavigation(NavigationView navigation)
        {
            foreach (var entry in WalkMenu(navigation.MenuItems, string.Empty))
                yield return entry;
            foreach (var entry in WalkMenu(navigation.FooterMenuItems, string.Empty))
                yield return entry;
        }

        private static IEnumerable<SearchEntry> WalkMenu(IEnumerable items, string group)
        {
            foreach (var raw in items)
            {
                if (raw is not NavigationViewItem item) continue;
                if (Equals(item.Tag, ToolkitGroupTag)) continue; // 工具箱条目由工具箱来源提供

                var title = item.Content as string ?? string.Empty;
                var pageType = item.TargetPageType;
                if (pageType != null && pageType != typeof(SearchPage))
                {
                    yield return new SearchEntry
                    {
                        Id = "nav:" + pageType.FullName,
                        Name = title,
                        NameResolved = true, // 菜单文字已是当前语言，不再翻译
                        Location = group,
                        PageType = pageType,
                        IconName = item.Icon is SymbolIcon icon ? icon.Symbol.ToString() : "Search24",
                        IsEnabled = item.IsEnabled,
                    };
                }

                foreach (var child in WalkMenu(item.MenuItems, pageType == null ? title : group))
                    yield return child;
            }
        }

        // ─────────── 跳转 ───────────

        public static async Task GoAsync(SearchEntry entry)
        {
            if (entry == null) return;
            if (entry.Activate != null)
            {
                entry.Activate();
                return;
            }
            if (entry.PageType == null) return;

            var provider = App.ServiceProvider;
            if (provider == null) return;
            if (provider.GetService(typeof(INavigationService)) is not INavigationService navigation) return;

            navigation.Navigate(entry.PageType);
            var page = await WaitForPageAsync(entry.PageType);
            if (page == null || string.IsNullOrEmpty(entry.AnchorId)) return;

            var target = Locate(page, entry.AnchorId);
            if (target == null) return;

            Reveal(target);
            page.UpdateLayout();
            target.BringIntoView();
            Highlight(page, target);
        }

        private static Frame? _contentFrame;

        /// <summary>
        /// 等待目标页面显示并完成一次布局；超时返回 null。
        /// 注意：不能在这里调用页面提供者的 GetPage——项目页面按临时对象注册，每调用一次就会新建一个页面实例，
        /// 拿到的永远不是正在显示的那个页面。这里只读取导航内容框（Frame）里当前显示的页面，不新建任何对象。
        /// </summary>
        public static async Task<FrameworkElement?> WaitForPageAsync(Type pageType, int timeoutMs = 3000)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return null;

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                var page = FindShownPage(pageType);
                if (page != null && page.IsLoaded)
                {
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    return page;
                }
                await Task.Delay(10);
            }
            return null;
        }

        /// <summary>主窗口导航控件里的内容框；它的 Content 就是当前显示的页面。</summary>
        private static Frame? FindContentFrame()
        {
            if (_contentFrame != null) return _contentFrame;
            if (App.ServiceProvider?.GetService(typeof(MainWindow)) is not DependencyObject root) return null;
            _contentFrame = Descendants(root).OfType<Frame>().FirstOrDefault();
            return _contentFrame;
        }

        /// <summary>只读查找：返回内容框里正在显示的、类型匹配的页面，找不到返回 null。</summary>
        private static FrameworkElement? FindShownPage(Type pageType)
        {
            var frame = FindContentFrame();
            if (frame == null) return null;

            if (frame.Content is FrameworkElement content && content.GetType() == pageType)
                return content;

            return Descendants(frame).OfType<FrameworkElement>().FirstOrDefault(e => e.GetType() == pageType);
        }

        private static FrameworkElement? Locate(FrameworkElement page, string anchorId)
        {
            var resolved = (page.DataContext as ISearchJumpTarget)?.ResolveSearchAnchor(anchorId);
            page.UpdateLayout();

            if (resolved is FrameworkElement element)
                return element;

            if (resolved != null)
            {
                var container = FindContainer(page, resolved);
                if (container != null)
                    return container;
            }

            return FindById(page, anchorId) ?? FindInVirtualizedLists(page, anchorId);
        }

        private static FrameworkElement? FindContainer(FrameworkElement page, object item)
        {
            foreach (var itemsControl in Descendants(page).OfType<ItemsControl>())
            {
                if (itemsControl is TreeViewItem treeItem && ReferenceEquals(treeItem.DataContext, item))
                    return treeItem;
                if (itemsControl.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container)
                    return container;
            }
            return null;
        }

        private static FrameworkElement? FindById(DependencyObject node, string anchorId)
        {
            if (node is FrameworkElement element && string.Equals(Searchable.GetId(element), anchorId, StringComparison.Ordinal))
                return element;

            if (node is not Visual) return null;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var found = FindById(VisualTreeHelper.GetChild(node, i), anchorId);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>列表开了虚拟化时，没滚动到的条目还没有生成界面元素，逐项滚动生成后再找。</summary>
        private static FrameworkElement? FindInVirtualizedLists(FrameworkElement page, string anchorId)
        {
            foreach (var itemsControl in Descendants(page).OfType<ItemsControl>().ToList())
            {
                foreach (var item in itemsControl.Items)
                {
                    var container = itemsControl.ItemContainerGenerator.ContainerFromItem(item);
                    if (container == null)
                    {
                        if (itemsControl is not ListBox listBox) continue;
                        listBox.ScrollIntoView(item);
                        itemsControl.UpdateLayout();
                        container = itemsControl.ItemContainerGenerator.ContainerFromItem(item);
                    }
                    if (container == null) continue;

                    var found = FindById(container, anchorId);
                    if (found != null) return found;
                }
            }
            return null;
        }

        /// <summary>展开目标所在的全部折叠卡片，并选中它所在的列表项，保证目标可见。</summary>
        private static void Reveal(FrameworkElement target)
        {
            for (var node = (DependencyObject)target; node != null; node = ParentOf(node))
            {
                switch (node)
                {
                    case Expander expander:
                        expander.IsExpanded = true;
                        break;
                    case ListBoxItem listBoxItem:
                        listBoxItem.IsSelected = true;
                        break;
                    case TreeViewItem treeItem:
                        treeItem.IsExpanded = true;
                        break;
                    default:
                        SetIsExpandedIfPresent(node);
                        break;
                }
            }
            target.UpdateLayout();
        }

        /// <summary>CardExpander 等非标准 Expander：有 IsExpanded 属性就直接置 true。</summary>
        private static void SetIsExpandedIfPresent(DependencyObject node)
        {
            var type = node.GetType();
            if (!IsExpandedProperties.TryGetValue(type, out var property))
            {
                property = type.GetProperty("IsExpanded", BindingFlags.Public | BindingFlags.Instance);
                if (property == null || !typeof(bool).IsAssignableFrom(property.PropertyType) || !property.CanWrite)
                    property = null;
                IsExpandedProperties[type] = property;
            }
            property?.SetValue(node, true);
        }

        private static DependencyObject? ParentOf(DependencyObject node) =>
            node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            if (root is not Visual) yield break;
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        // ─────────── 高亮 ───────────

        private static void Highlight(FrameworkElement page, FrameworkElement target)
        {
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(page);
            if (layer == null) return;

            var adorner = new HighlightAdorner(page, target);
            layer.Add(adorner);

            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400))
            {
                BeginTime = TimeSpan.FromMilliseconds(HighlightDuration.TotalMilliseconds - 400),
            };
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Render, (_, _) => adorner.InvalidateVisual(), page.Dispatcher);
            timer.Start();
            fade.Completed += (_, _) =>
            {
                timer.Stop();
                layer.Remove(adorner);
            };
            adorner.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>挂在页面根元素上、沿目标边框描一圈强调色，约 1.5 秒后淡出。</summary>
        private sealed class HighlightAdorner : System.Windows.Documents.Adorner
        {
            private readonly FrameworkElement _target;
            private readonly System.Windows.Media.Pen _pen;

            public HighlightAdorner(UIElement adornedElement, FrameworkElement target) : base(adornedElement)
            {
                _target = target;
                IsHitTestVisible = false;

                var brush = Application.Current?.TryFindResource("AccentTextFillColorPrimaryBrush") as Brush
                            ?? SystemColors.HighlightBrush;
                if (brush.CanFreeze) brush.Freeze();
                _pen = new System.Windows.Media.Pen(brush, 2);
                _pen.Freeze();
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                if (_target.RenderSize.Width <= 0 || _target.RenderSize.Height <= 0) return;

                Rect bounds;
                try
                {
                    bounds = _target.TransformToAncestor(AdornedElement).TransformBounds(new Rect(_target.RenderSize));
                }
                catch (InvalidOperationException)
                {
                    return;
                }
                if (bounds.IsEmpty || double.IsNaN(bounds.Left) || double.IsInfinity(bounds.Width)) return;

                var rect = new Rect(bounds.Left + 1, bounds.Top + 1, Math.Max(0, bounds.Width - 2), Math.Max(0, bounds.Height - 2));
                drawingContext.DrawRectangle(null, _pen, rect);
            }
        }
    }
}
