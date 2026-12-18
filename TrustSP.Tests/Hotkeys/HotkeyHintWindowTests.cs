using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrustSP.Models;
using TrustSP.Views.Windows;
using Xunit;

namespace TrustSP.Tests.Hotkeys
{
    /// <summary>快捷键提示窗口：高度测量、可视行数设置、以及「循环滚动时每一帧都画满可视区」。</summary>
    public class HotkeyHintWindowTests
    {
        private const double RowHeight = 22;   // 与窗口里每行的高度一致

        private static List<HotkeyHintEntry> Entries(int n)
        {
            var entries = new List<HotkeyHintEntry>();
            for (int i = 0; i < n; i++) entries.Add(new HotkeyHintEntry($"功能{i}", $"F{i + 1}"));
            return entries;
        }

        /// <summary>在独立 STA 线程里建窗并执行，把异常带回来。</summary>
        private static string RunOnSta(Action<HotkeyHintWindow, System.Text.StringBuilder> body)
        {
            Exception? error = null;
            var info = new System.Text.StringBuilder();
            var t = new Thread(() =>
            {
                try
                {
                    var win = new HotkeyHintWindow();
                    body(win, info);
                    win.Close();
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            if (!t.Join(TimeSpan.FromSeconds(30))) Assert.Fail("窗口测试超时");
            Assert.Null(error);
            return info.ToString();
        }

        /// <summary>
        /// 把窗口画成位图，数一数可视区里实际画出了几行（每行右侧都有一个黄色的按键文字）。
        /// 位图按 2 倍尺寸画，所以行高是 44 像素。
        /// </summary>
        private static int CountRenderedRows(HotkeyHintWindow win, out string detail)
        {
            const int scale = 2;
            int w = (int)Math.Ceiling(win.ActualWidth) * scale;
            int h = (int)Math.Ceiling(win.ActualHeight) * scale;
            var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(win);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);

            int bands = 0; bool inBand = false; int first = -1, last = -1;
            for (int y = 0; y < h; y++)
            {
                bool yellow = false;
                for (int x = w - 160; x < w - 8 && !yellow; x += 2)
                {
                    int o = (y * w + x) * 4;
                    // 黄色按键文字：蓝低、红高、绿高
                    if (px[o + 2] < 150 && px[o] > 200 && px[o + 1] > 180) yellow = true;
                }
                if (yellow && !inBand) { bands++; if (first < 0) first = y; }
                if (yellow) last = y;
                inBand = yellow;
            }
            detail = $"{bands} 行，纵向 {first}~{last} 像素";
            return bands;
        }

        [Fact]
        public void ContentHeight_Should_Be_Positive_Before_And_After_Show()
        {
            double before = 0, after = 0, shown = 0;
            RunOnSta((win, _) =>
            {
                win.SetEntries(Entries(11));
                before = win.ContentHeight;
                shown = win.ShowAt(-30000, -30000, 450);
                after = win.ContentHeight;
            });

            Assert.True(before > 0, $"未显示时高度应为正，实际 {before}");
            Assert.True(after > 0, $"显示后高度应为正，实际 {after}");
            Assert.Equal(before, shown, 1);   // 同一内容，显示前后量的高度要一致，否则位置会跳
            Assert.True(after < 200, $"默认 4 行，窗口高度应较小，实际 {after}");
        }

        [Fact]
        public void VisibleRows_Should_Change_Height_And_Clamp()
        {
            double four = 0, seven = 0, tooBig = 0, tooSmall = 0;
            var rows = new List<int>();
            RunOnSta((win, _) =>
            {
                win.SetEntries(Entries(11));
                win.ShowAt(-30000, -30000, 450);
                four = win.ContentHeight;

                win.SetVisibleRows(7);
                seven = win.ContentHeight;
                rows.Add(win.VisibleRows);

                win.SetVisibleRows(999);
                tooBig = win.ContentHeight;
                rows.Add(win.VisibleRows);

                win.SetVisibleRows(0);
                tooSmall = win.ContentHeight;
                rows.Add(win.VisibleRows);
            });

            Assert.Equal(7, seven - four, 1);            // 每多一行高 22
            Assert.Equal(four, tooSmall, 1);
            Assert.Equal(HotkeyHintWindow.MaxRows, rows[1]);
            Assert.Equal(HotkeyHintWindow.MinRows, rows[2]);
            Assert.True(tooBig > seven, "行数越多窗口越高");
        }

        [Fact]
        public void Should_Roll_Only_When_More_Entries_Than_Visible_Rows()
        {
            bool rollingWithNine = false, rollingAfterHide = false, rollingWithThree = false, rollingAfterRowsRaised = false;
            RunOnSta((win, _) =>
            {
                win.SetEntries(Entries(9));
                win.ShowAt(-30000, -30000, 450);
                rollingWithNine = win.IsRolling;

                win.HideHint();
                rollingAfterHide = win.IsRolling;

                win.SetEntries(Entries(3));
                win.ShowAt(-30000, -30000, 450);
                rollingWithThree = win.IsRolling;

                // 3 条、可视 3 行：不用滚；把行数调到 2 就该滚
                win.SetVisibleRows(2);
                rollingAfterRowsRaised = win.IsRolling;
            });

            Assert.True(rollingWithNine, "条数超过可视行数时应循环滚动");
            Assert.False(rollingAfterHide, "隐藏后不应继续滚动");
            Assert.False(rollingWithThree, "条数不超过可视行数时应静止");
            Assert.True(rollingAfterRowsRaised, "把可视行数调到比条数小之后应开始滚动");
        }

        /// <summary>滚动推进只做位移算术：速度稳定，滚满一圈回到起点，不改可视区高度。</summary>
        [Fact]
        public void AdvanceScroll_Should_Move_And_Wrap()
        {
            double after1s = 0, afterWrap = 0, height = 0;
            RunOnSta((win, _) =>
            {
                var shift = (System.Windows.Media.TranslateTransform)win.FindName("RollShift");
                win.SetEntries(Entries(8));
                win.SetVisibleRows(5);
                win.ShowAt(-30000, -30000, 450);
                height = win.ContentHeight;

                win.AdvanceScroll(TimeSpan.FromSeconds(1));   // 20 px/s
                after1s = shift.Y;
                win.AdvanceScroll(TimeSpan.FromSeconds(10));  // 累计 220 px，一圈 176 px，应回到 44 px
                afterWrap = shift.Y;
            });

            Assert.Equal(-20, after1s, 1);
            Assert.Equal(-44, afterWrap, 1);
            Assert.True(height > 0);
        }

        /// <summary>滚动速度有上下限，且改速度立即影响位移，不需要重建窗口。</summary>
        [Fact]
        public void ScrollSpeed_Should_Clamp_And_Take_Effect()
        {
            double normal = 0, slow = 0, fast = 0;
            RunOnSta((win, _) =>
            {
                var shift = (System.Windows.Media.TranslateTransform)win.FindName("RollShift");
                win.SetEntries(Entries(8));
                win.ShowAt(-30000, -30000, 450);

                win.AdvanceScroll(TimeSpan.FromSeconds(1));
                normal = shift.Y;

                win.SetScrollSpeed(1);   // 低于下限 → 收到 5
                win.AdvanceScroll(TimeSpan.FromSeconds(1));
                slow = shift.Y;

                win.SetScrollSpeed(999); // 高于上限 → 收到 40
                win.AdvanceScroll(TimeSpan.FromSeconds(1));
                fast = shift.Y;
            });

            Assert.Equal(-20, normal, 1);
            Assert.Equal(-25, slow, 1);    // 20 + 5
            Assert.Equal(-65, fast, 1);    // 25 + 40
            Assert.Equal(5, HotkeyHintWindow.MinScrollSpeed);
            Assert.Equal(40, HotkeyHintWindow.MaxScrollSpeed);
        }

        /// <summary>
        /// 回归：滚动时可视区必须始终画满，而且滚过一遍要见到全部条目。
        /// 之前可视区用 Border 承载内容，内容比可视区高时被裁成「只有最前面几行能画出来」，后面的条目永远不显示。
        /// </summary>
        [Fact]
        public void Rolling_Should_Show_Every_Entry_And_Keep_Viewport_Full()
        {
            var report = new System.Text.StringBuilder();
            var seen = new HashSet<string>();
            int shortFrames = 0;

            RunOnSta((win, _) =>
            {
                const int n = 11;
                var shift = (System.Windows.Media.TranslateTransform)win.FindName("RollShift");
                win.SetEntries(Entries(n));
                win.ShowAt(-30000, -30000, 450);
                win.UpdateLayout();

                // 关掉动画，手动把列表停在滚动的各个位置上逐帧检查。
                // 停在整行位置时可视区应正好 4 行；停在半行位置时上下各露半行，至少 3 行整行。
                shift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
                double onePass = n * RowHeight;
                for (int step = 0; step <= n * 4; step++)
                {
                    double offset = step * RowHeight / 4;
                    shift.Y = -offset;
                    win.UpdateLayout();
                    int rows = CountRenderedRows(win, out string detail);
                    bool wholeRow = step % 4 == 0;
                    bool bad = wholeRow ? rows != HotkeyHintWindow.DefaultVisibleRows : rows < HotkeyHintWindow.DefaultVisibleRows - 1;
                    if (bad)
                    {
                        shortFrames++;
                        report.AppendLine($"偏移 {offset:F0} 时画出的按键行：{detail}");
                    }

                    // 记录这一帧里出现在可视区内的行
                    var roll = (System.Windows.FrameworkElement)win.FindName("Roll");
                    var viewport = (System.Windows.FrameworkElement)win.FindName("Viewport");
                    double viewportTop = viewport.TransformToAncestor(win).Transform(new System.Windows.Point(0, 0)).Y;
                    foreach (var text in AllTextBlocks(roll))
                    {
                        var topLeft = text.TransformToAncestor(win).Transform(new System.Windows.Point(0, 0));
                        double textY = topLeft.Y + text.ActualHeight / 2;
                        if (textY >= viewportTop && textY <= viewportTop + viewport.ActualHeight)
                            seen.Add(text.Text);
                    }
                }
            });

            var missing = new List<string>();
            for (int i = 0; i < 11; i++)
                if (!seen.Contains($"功能{i}") || !seen.Contains($"F{i + 1}")) missing.Add($"功能{i} / F{i + 1}");
            Assert.True(shortFrames == 0 && missing.Count == 0,
                $"可视区没画满的帧数：{shortFrames}\n{report}滚动一遍后没见到的行：{(missing.Count == 0 ? "无" : string.Join("，", missing))}");
        }

        private static IEnumerable<System.Windows.Controls.TextBlock> AllTextBlocks(System.Windows.DependencyObject root)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is System.Windows.Controls.TextBlock tb) yield return tb;
                foreach (var inner in AllTextBlocks(child)) yield return inner;
            }
        }
    }
}
