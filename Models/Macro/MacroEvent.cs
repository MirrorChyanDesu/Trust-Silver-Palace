using System.Text.Json.Serialization;

namespace TrustSP.Models.Macro
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MacroEventType
    {
        KeyDown, KeyUp,
        MouseMoveTo, MouseMoveBy,
        MouseDown, MouseUp,
        MouseWheel
    }

    public class MacroEvent
    {
        public MacroEventType Type { get; set; }
        public long Time { get; set; } 
        public int? KeyCode { get; set; }
        public int? MouseX { get; set; }
        public int? MouseY { get; set; }
        public string? MouseButton { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CameraOrientation { get; set; }
        /// <summary>录制该事件时的坐标快照；录制时未开抓包则为 null（回放时跳过位置校验）。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PositionSnapshot? Position { get; set; }
    }
}