using System.Text.Json.Serialization;
namespace TrustSP.Models.Macro
{
    /// <summary>回放位置门控模式。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PositionGateMode
    {
        /// <summary>不校验（默认，兼容旧宏与"任意位置都能用"的宏）。</summary>
        Off,
        /// <summary>回放前比对录制起点，超容差则拒绝回放。</summary>
        StartOnly,
        /// <summary>回放中周期性比对，漂移超容差则中止并安全收摊。</summary>
        Continuous
    }
    /// <summary>录制模式。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RecordMode
    {
        /// <summary>纯键鼠宏（默认；旧宏文件缺字段时按此处理）。</summary>
        MacroOnly,
        /// <summary>纯定位轨迹（不含键鼠事件）。</summary>
        PositionOnly,
        /// <summary>键鼠宏 + 定位轨迹合并。</summary>
        MacroPosition
    }
    public class MacroInfo
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double RecordDpi { get; set; }
        /// <summary>位置门控模式。默认 Off：旧宏、以及录制时没开抓包的宏都不受影响。</summary>
        public PositionGateMode PositionGate { get; set; } = PositionGateMode.Off;
        /// <summary>容差（厘米，世界坐标平面距离）。存在宏文件里而非全局配置——跑图宏和打本宏容差差别很大。</summary>
        public double PositionGateRadiusCm { get; set; } = 300;
        /// <summary>Continuous 模式下，每隔多少个"带坐标"事件校验一次。</summary>
        public int PositionGateCheckEvery { get; set; } = 20;
        /// <summary>录制模式。默认 MacroOnly：旧宏缺字段时按纯宏处理。</summary>
        public RecordMode RecordMode { get; set; } = RecordMode.MacroOnly;
        /// <summary>定位轨迹点数（保存时写入 PositionTrack.Count，列表展示用）。</summary>
        public int PositionSampleCount { get; set; }
    }
}
