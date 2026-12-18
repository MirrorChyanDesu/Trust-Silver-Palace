using System;
using TrustSP.Models.Position;
namespace TrustSP.Models.Macro
{
    /// <summary>
    /// 录制时挂在 MacroEvent 上的坐标快照（世界坐标 + 地图像素）。
    /// 刻意不复用 PositionSample：① 避免 record 构造绑定在缺字段时静默补 0；
    /// ② 让宏文件格式不随抓包模型演进；③ Width 对门控无意义。
    /// </summary>
    public sealed class PositionSnapshot
    {
        /// <summary>世界坐标 X（厘米）</summary>
        public double X { get; set; }
        public double Y { get; set; }
        /// <summary>高度（厘米），门控时忽略</summary>
        public double Z { get; set; }
        /// <summary>地图像素坐标</summary>
        public double MapPx { get; set; }
        public double MapPy { get; set; }
        public string? AreaName { get; set; }
        public DateTime Timestamp { get; set; }
        public static PositionSnapshot? From(PositionSample? s)
        {
            if (s == null) return null;
            return new PositionSnapshot
            {
                X = s.X, Y = s.Y, Z = s.Z,
                MapPx = s.MapPx, MapPy = s.MapPy,
                AreaName = s.AreaName,
                Timestamp = s.Timestamp
            };
        }
        /// <summary>平面距离（厘米），忽略 Z。</summary>
        public double Distance2DTo(PositionSnapshot? other)
        {
            if (other == null) return double.NaN;
            double dx = X - other.X, dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
