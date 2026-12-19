using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TrustSP.Helpers;

namespace TrustSP.Views.Pages
{
    /// <summary>
    /// 交流社区页：展示官方 QQ 群列表（数据与 Assets/Docs/Web/Nte_QQGroup.html 一致），
    /// 支持一键复制群号与打开加群链接。纯 XAML 静态内容，不依赖 ViewModel。
    /// </summary>
    public partial class CommunityPage : UserControl
    {
        // 目前只有一个官方群：群号与页面里「复制群号」按钮的 Tag 保持一致
        private const string QqGroupNumber = "1140863015";
        // 官方加群链接（群主生成的邀请链接，直接拉起 QQ 加入 1140863015 群）
        private const string JoinQqGroupUrl = "https://qm.qq.com/q/LOFjdqvQI2";

        public CommunityPage()
        {
            InitializeComponent();
        }

        private async void CopyGroupNumber_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button button || button.Tag is not string groupNumber
                || string.IsNullOrWhiteSpace(groupNumber))
                return;

            try
            {
                // 完全限定名：项目同时启用了 WinForms，避免与 System.Windows.Forms.Clipboard 歧义
                System.Windows.Clipboard.SetText(groupNumber);
            }
            catch
            {
                // 剪贴板被其他进程占用时静默失败，不弹窗打断
                return;
            }

            // 按钮文字临时切换为“已复制”做反馈，1.5 秒后恢复；文案走 TranslationService，切换语言后也不会串
            button.Content = TranslationService.Instance["已复制"];
            await Task.Delay(1500);
            button.Content = TranslationService.Instance["复制群号"];
        }

        private void JoinQQGroup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(JoinQqGroupUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"无法打开群组页面：{ex.Message}\n可复制群号后在 QQ 中搜索加入。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }
}