using System.Windows;
using TrustSP.Helpers.Presentation;
using TrustSP.Models.Search;
using TrustSP.ViewModels.Pages;

namespace TrustSP.Views.Pages
{
    /// <summary>搜索页：搜索框 + 搜索按钮 + 带编号的结果列表。点击结果后由本页执行跳转、滚动和高亮。</summary>
    public partial class SearchPage : UserControl
    {
        public SearchPage(SearchPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            // 搜索页每次进入都会新建，而 VM 是共用的：离开页面时必须取消订阅，否则点击一次结果会触发多次跳转。
            Action<SearchEntry> jumpHandler = entry => _ = SearchNavigator.GoAsync(entry);
            viewModel.JumpRequested += jumpHandler;
            Unloaded += (_, _) => viewModel.JumpRequested -= jumpHandler;
            Loaded += (_, _) =>
            {
                // 重新进入搜索页时刷新历史（切换语言后名称会变）
                viewModel.RefreshHistory();
                FocusSearchBox();
            };
        }

        /// <summary>把光标放进搜索框（进入页面或按 Ctrl+K 呼出时调用）。</summary>
        public void FocusSearchBox()
        {
            if (!SearchBox.IsLoaded) return;
            SearchBox.Focus();
            System.Windows.Input.Keyboard.Focus(SearchBox);
        }

        private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            if (DataContext is SearchPageViewModel viewModel)
                viewModel.SearchCommand.Execute(null);
        }
    }
}
