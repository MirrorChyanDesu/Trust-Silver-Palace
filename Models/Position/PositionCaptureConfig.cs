namespace TrustSP.Models.Position
{
    /// <summary>
    /// 抓包定位可调参数（魔法数字归位，红线 5）。
    /// 注意：协议内部常量（WireProfile 的 3/219 等）属于解码器约定，不是可调参数，不在此列。
    /// 通过 AppConfig.PositionCapture 持久化；Start() 时读取，改参数后下次启动会话即生效。
    /// </summary>
    public sealed class PositionCaptureConfig
    {
        /// <summary>连续命中多少帧同一协议组合后锁定（防偶发误判）。</summary>
        public int LockFrameCount { get; set; } = 3;
        /// <summary>区域归属最大距离（米）：最近地标超过此距离则记为"野外"。</summary>
        public double AreaMatchRadiusMeters { get; set; } = 300.0;
        /// <summary>RX 日志限流窗口（毫秒）：窗口内协议相关包汇总为 1 条（包数/字节/端口/prefix）。</summary>
        public int RxLogThrottleMs { get; set; } = 5000;
        /// <summary>POS 面板日志最小移动距离（厘米）：移动不足此值且区域未变时不记录（文件日志仍逐帧）。</summary>
        public double TracePosMinMoveCm { get; set; } = 300.0;
        /// <summary>POS 心跳间隔（秒）：静止时也按此间隔记一条，证明链路存活。</summary>
        public int TraceHeartbeatSec { get; set; } = 30;
        /// <summary>
        /// 抓包网卡（LibPcap 设备名，形如 \Device\NPF_{GUID}）。
        /// 由「网卡设置」弹窗写入，仅定位抓包链路使用（DPS 抓包配置独立不受影响）。
        /// 空字符串 = 由 PositionCaptureSource 自动选择。
        /// </summary>
        public string CaptureDeviceName { get; set; } = string.Empty;
    }
}
