using System.Linq;
using TrustSP.Models;
using TrustSP.Services.Implementations;
using Xunit;

namespace TrustSP.Tests.Hotkeys
{
    /// <summary>快捷键遮罩提示的内容生成规则。</summary>
    public class HotkeyHintEntryTests
    {
        private static HotKeySettingModel Item(string name, string key)
            => new(name, name, key, nameof(HotKeyTypeEnum.KeyboardMonitor));

        [Fact]
        public void Should_List_Only_Bound_Items_In_Tree_Order()
        {
            var start = Item("启动停止 TrustSP", "F1");
            var ctl = new HotKeySettingModel("启动控制");
            ctl.Children.Add(Item("打开日志", "F2"));
            ctl.Children.Add(Item("打开预览窗口窗口", ""));

            var entries = HotkeyCoordinatorService.BuildHintEntries(new[] { start, ctl });

            Assert.Equal(2, entries.Count);
            Assert.Equal(new HotkeyHintEntry("启动停止 TrustSP", "F1"), entries[0]);
            Assert.Equal(new HotkeyHintEntry("打开日志", "F2"), entries[1]);
        }

        [Fact]
        public void Should_Prefix_Deep_Items_With_Parent_Directory_Name()
        {
            var toolkit = new HotKeySettingModel("工具箱");
            var editor = new HotKeySettingModel("图片编辑器");
            editor.Children.Add(Item("撤销", "Ctrl+Z"));
            toolkit.Children.Add(editor);

            var entries = HotkeyCoordinatorService.BuildHintEntries(new[] { toolkit });

            var e = Assert.Single(entries);
            Assert.Equal("图片编辑器 › 撤销", e.Name);
            Assert.Equal("Ctrl+Z", e.Key);
        }

        [Fact]
        public void Should_Return_Empty_When_Nothing_Bound()
        {
            var ctl = new HotKeySettingModel("启动控制");
            ctl.Children.Add(Item("打开日志", ""));

            Assert.Empty(HotkeyCoordinatorService.BuildHintEntries(new[] { ctl }));
        }
    }
}
