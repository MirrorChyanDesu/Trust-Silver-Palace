using System;
using System.Windows;
using System.Windows.Controls;
using TrustSP.ViewModels;
using Wpf.Ui.Controls;

namespace TrustSP.Views
{
    public partial class MapMatchDebugWindow : FluentWindow
    {
        private MapMatchDebugWindowViewModel? _vm;

        public MapMatchDebugWindow()
        {
            InitializeComponent();

            // 窗口的 DataContext 由 WindowService 在构造之后注入，所以订阅 DataContextChanged
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) => { CenterOnMarker(); UpdateTiles(); };
            SizeChanged += (_, _) => { CenterOnMarker(); UpdateTiles(); };
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null)
                _vm.MarkerMoved -= OnMarkerMoved;

            _vm = e.NewValue as MapMatchDebugWindowViewModel;

            if (_vm != null)
                _vm.MarkerMoved += OnMarkerMoved;
        }

        private void OnMarkerMoved(double x, double y) => CenterOnMarker();

        /// <summary>
        /// 把视口滚到红点中央：红点在地图坐标系里的位置不变，移动的是 ScrollViewer。
        /// 仅在「1:1 + 跟随开」时生效；缩略图模式整图可见，无需滚动。
        /// </summary>
        private void CenterOnMarker()
        {
            if (_vm is not { IsFollowMode: true, IsOneToOne: true, IsMarkerVisible: true }) return;

            // 刚切换模式时布局可能还没跑完，排到队列尾部再取 Extent/Viewport
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_vm is not { IsFollowMode: true, IsOneToOne: true, IsMarkerVisible: true }) return;

                double viewportW = MapScrollViewer.ViewportWidth;
                double viewportH = MapScrollViewer.ViewportHeight;
                if (viewportW <= 0 || viewportH <= 0) return;

                double maxX = Math.Max(0, MapScrollViewer.ExtentWidth - viewportW);
                double maxY = Math.Max(0, MapScrollViewer.ExtentHeight - viewportH);

                // 1:1 模式 Viewbox.Stretch=None，MarkerX/Y 就是原图像素，直接对应 ScrollViewer 内容坐标
                double targetX = Math.Clamp(_vm.MarkerX - viewportW / 2, 0, maxX);
                double targetY = Math.Clamp(_vm.MarkerY - viewportH / 2, 0, maxY);

                MapScrollViewer.ScrollToHorizontalOffset(targetX);
                MapScrollViewer.ScrollToVerticalOffset(targetY);
            }));
        }

        private void MapScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateTiles();
        private void MapScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTiles();

        /// <summary>滚动/尺寸变化后，让瓦片画布加载当前视口覆盖的瓦片。</summary>
        private void UpdateTiles()
        {
            if (_vm is not { IsOneToOne: true }) return;
            TileCanvas.UpdateViewport(
                MapScrollViewer.HorizontalOffset,
                MapScrollViewer.VerticalOffset,
                MapScrollViewer.ViewportWidth,
                MapScrollViewer.ViewportHeight);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_vm != null)
                _vm.MarkerMoved -= OnMarkerMoved;
            base.OnClosed(e);
        }
    }
}
