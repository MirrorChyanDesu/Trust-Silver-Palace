using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Wpf.Ui.Controls;

namespace TrustSP.Helpers
{
    /// <summary>
    /// 给 CardExpander 增加平滑的「高度」展开/收起动画。
    /// 默认 WPF-UI 模板布局高度是瞬间撑开、内容再滑入，列表下方会猛跳一下；
    /// 本行为改为：内容区高度从 0 平滑增长到实际高度（收起时平滑收回 0），
    /// 列表下方随之平滑推移，同时内容淡入。
    /// 模板中需要有名为 PART_SmoothContentHost 的 Border 承载内容。
    /// 用法（隐式样式内）：&lt;Setter Property="helpers:SmoothExpandBehavior.Enabled" Value="True"/&gt;
    /// </summary>
    public static class SmoothExpandBehavior
    {
        private const string HostPartName = "PART_SmoothContentHost";
        private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(240);

        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(SmoothExpandBehavior), new PropertyMetadata(false, OnEnabledChanged));

        public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
        public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Expander exp) return;
            if ((bool)e.NewValue)
            {
                exp.Expanded += OnExpanded;
                exp.Collapsed += OnCollapsed;
                exp.Loaded += OnLoaded;
            }
            else
            {
                exp.Expanded -= OnExpanded;
                exp.Collapsed -= OnCollapsed;
                exp.Loaded -= OnLoaded;
            }
        }

        private static Border? GetHost(Expander exp)
        {
            if (exp.Template == null) exp.ApplyTemplate();
            return exp.Template?.FindName(HostPartName, exp) as Border;
        }

        /// <summary>模板应用完成后同步初始状态：收起则把内容区高度钉在 0。</summary>
        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null || exp.IsExpanded) return;
            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.Height = 0;
        }

        private static void OnExpanded(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null) return;

            // 结束可能仍持有控件的旧动画
            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.BeginAnimation(UIElement.OpacityProperty, null);

            // 临时放开高度测量内容期望高度，再从 0 平滑展开
            host.Height = double.NaN;
            host.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double target = host.DesiredSize.Height;
            if (target <= 0 || double.IsInfinity(target))
            {
                host.Opacity = 1;
                return; // 没有可展开的内容，直接还原
            }

            host.Height = 0;
            var grow = new DoubleAnimation(0, target, Duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            grow.Completed += (_, _) =>
            {
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = double.NaN; // 动画结束交还自动高度
            };
            host.BeginAnimation(FrameworkElement.HeightProperty, grow);

            var fade = new DoubleAnimation(0, 1, Duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            host.Opacity = 0;
            host.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private static void OnCollapsed(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null) return;

            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.BeginAnimation(UIElement.OpacityProperty, null);

            double current = host.ActualHeight;
            if (double.IsNaN(host.Height) || current <= 0.5)
            {
                host.Height = 0;
                host.Opacity = 1;
                return;
            }

            // 锁定当前高度作为起点，平滑收回 0
            host.Height = current;
            var shrink = new DoubleAnimation(current, 0, Duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            shrink.Completed += (_, _) =>
            {
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = 0;
            };
            host.BeginAnimation(FrameworkElement.HeightProperty, shrink);
        }
    }
}
