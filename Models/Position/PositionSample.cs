using System;

namespace TrustSP.Models.Position
{
    /// <summary>
    /// 一条定位样本（抓包解码所得，纯数据、无行为）。
    /// X/Y/Z 为世界坐标（厘米）；MapPx/MapPy 为换算后的地图像素坐标，供打点窗口使用。
    /// MapId 为世界组标识（main/4n/bank）；一期恒为 "main"（签名只记日志不改行为），二期由状态机填充。
    /// </summary>
    public sealed record PositionSample(
        double X,
        double Y,
        double Z,
        double MapPx,
        double MapPy,
        int Width,
        string AreaName,
        DateTime Timestamp,
        string MapId = "main");
}
