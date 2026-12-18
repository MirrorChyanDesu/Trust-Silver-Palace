using System.Collections.Generic;

namespace TrustSP.Models.Macro
{
    public class MacroFile
    {
        public int SchemaVersion { get; set; } = 1;
        public MacroInfo Info { get; set; } = new();
        public List<MacroEvent> MacroEvents { get; set; } = new();
        /// <summary>定位轨迹（v2 新增；纯定位/合并模式写入，旧宏为空列表）。</summary>
        public List<PositionTrackPoint> PositionTrack { get; set; } = new();
    }
}