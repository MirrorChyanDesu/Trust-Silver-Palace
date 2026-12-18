using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using Wpf.Ui.Controls;
using TrustSP.ViewModels.Toolkit;

namespace TrustSP.Helpers.Presentation
{
    /// <summary>
    /// 工具箱侧边栏映射器(纯视图职责):描述符 → NavigationViewItem。
    /// Content 用绑定挂到 VM 的可观察属性(语言切换自动跟随);点击只转发 VM 命令。
    /// </summary>
    public static class ToolkitMenuBinder
    {
        private const string GroupTag = "ToolkitGroup";

        public static void Bind(NavigationView nav, ToolkitSectionViewModel vm)
        {
            if (nav == null || vm == null) return;
            if (nav.MenuItems.OfType<NavigationViewItem>().Any(i => Equals(i.Tag, GroupTag)))
                return; // 防重复注入

            var group = new NavigationViewItem
            {
                Tag = GroupTag,
                Icon = new SymbolIcon { Symbol = ParseIcon("ToolBox24") }
            };
            group.SetBinding(ContentControl.ContentProperty,
                new Binding(nameof(ToolkitSectionViewModel.GroupTitle)) { Source = vm });

            foreach (var item in vm.Tools)
            {
                var child = new NavigationViewItem
                {
                    Tag = item.Descriptor.Key,
                    IsEnabled = item.Descriptor.IsEnabled,
                    Icon = new SymbolIcon { Symbol = ParseIcon(item.Descriptor.IconName) }
                };
                child.SetBinding(ContentControl.ContentProperty,
                    new Binding(nameof(ToolkitToolItem.DisplayName)) { Source = item });

                if (item.Descriptor.IsEnabled)
                {
                    var captured = item;
                    child.PreviewMouseLeftButtonUp += (_, _) => vm.ActivateToolCommand.Execute(captured);
                }
                group.MenuItems.Add(child);
            }

            // 插到「辅助操控」之前 → 顺序为 自动化 → 工具箱 → 辅助操控 → 快捷键。
            // 不再用 MenuItems.Count-1 的"倒数第二"假设：导航项若被调序，按 Tag 定位依然正确。
            const string assistantTag = "AssistantNavItem";
            var assistantIndex = -1;
            for (var i = 0; i < nav.MenuItems.Count; i++)
                if (nav.MenuItems[i] is NavigationViewItem item && Equals(item.Tag, assistantTag))
                { assistantIndex = i; break; }

            var insertAt = assistantIndex >= 0
                ? assistantIndex
                : Math.Max(0, nav.MenuItems.Count - 1); // 找不到锚点时退回末项之前
            nav.MenuItems.Insert(insertAt, group);
        }

        private static SymbolRegular ParseIcon(string name) =>
            Enum.TryParse(name, out SymbolRegular symbol) ? symbol : SymbolRegular.Wrench24;
    }
}
