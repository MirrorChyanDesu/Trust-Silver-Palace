using System.Collections.Generic;

namespace TrustSP.Models.Pathing
{
    /// <summary>路线文件（.path.json）：闭环走位 PathPlayer 的输入。坐标全为厘米，与 PositionSample 同源零换算。</summary>
    public sealed class PathRoute
    {
        /// <summary>路线名（文件名去扩展）。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>地图 ID（一期恒 main）。</summary>
        public string MapId { get; set; } = "main";

        /// <summary>路点序列（按行进顺序，首点为起点）。</summary>
        public List<PathWaypoint> Waypoints { get; set; } = new();
    }

    /// <summary>单个路点：世界坐标（cm）。朝向提示仅诊断用途，PathPlayer 不读它做控制（防退回开环）。</summary>
    public sealed class PathWaypoint
    {
        /// <summary>世界坐标 X（厘米）。</summary>
        public double X { get; set; }

        /// <summary>世界坐标 Y（厘米）。</summary>
        public double Y { get; set; }

        /// <summary>录制时朝向（度，可空）——仅诊断，控制不读。</summary>
        public double? HeadingHint { get; set; }
    }
}
