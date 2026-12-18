using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.TaskConfigs
{
    /// <summary>
    /// 地图追踪（小地图匹配大地图）配置。
    /// 取值圆心/半径为 1080P 逻辑坐标下，全屏画面中小地图取值区的圆参数。
    /// 默认值 151/135/150 为初始采集参数，可先采集数据观察后再调整。
    /// </summary>
    public partial class MapMatchConfig : ObservableObject
    {
        /// <summary>小地图取值圆心 X（1080P 逻辑坐标）</summary>
        [ObservableProperty] private int _minimapCenterX = 161;

        /// <summary>小地图取值圆心 Y（1080P 逻辑坐标）</summary>
        [ObservableProperty] private int _minimapCenterY = 138;

        /// <summary>
        /// 小地图取值半径（像素）。
        /// 需覆盖完整小地图 + 中心箭头（半径 150 可保证箭头被掩码完整挖掉）。
        /// 过小会导致箭头残留污染匹配，过大会带入大量无关画面。
        /// </summary>
        [ObservableProperty] private int _minimapRadius = 112;

        /// <summary>小地图预览时是否保存采样图到 Data\MapDebug\MinimapSamples（采集数据用）</summary>
        [ObservableProperty] private bool _saveMinimapSamples = true;

        /// <summary>小地图预览窗口的显示缩放倍数（1=原尺寸，4=放大 4 倍）</summary>
        [ObservableProperty] private double _previewZoom = 2.0;
    }
}
