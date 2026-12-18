namespace TrustSP.Models.Macro
{
    /// <summary>
    /// 定位轨迹点：录制相对时间 + 坐标快照（快照内含抓包时间戳，即"双时间戳"）+ 朝向快照（诊断三件套）。
    /// 朝向是独立时钟（截图识别循环），与位置不同源不同帧——故记 HeadingAgeMs（写入时已算好的"朝向有多旧"），
    /// 而非墙钟时间戳（TimeMs 是相对刻度，墙钟与它对不齐，事后无法重建 age）。
    /// 无条件记录：不门控、不过滤。"朝向过期/置信度低"本身就是诊断金矿，由消费侧按需过滤。
    /// </summary>
    public sealed class PositionTrackPoint
    {
        /// <summary>录制相对时间（毫秒，与 MacroEvent.Time 同源同刻度）。</summary>
        public int TimeMs { get; set; }
        /// <summary>坐标快照（世界坐标 + 地图像素 + 抓包时间戳）。</summary>
        public PositionSnapshot Position { get; set; } = new();
        /// <summary>朝向角（度，0=上顺时针）。null=写入时朝向服务尚无有效读数。</summary>
        public double? HeadingDeg { get; set; }
        /// <summary>朝向样本在写入时刻的"年龄"（毫秒）：DateTime.Now − HeadingResult.Timestamp，写入时算好，与相对时钟无关。</summary>
        public long? HeadingAgeMs { get; set; }
        /// <summary>匹配置信度（0..1）。null=无有效读数。</summary>
        public double? HeadingConf { get; set; }
    }
}
