namespace TrustSP.Models.Pathing
{
    /// <summary>PathPlayer 闭环走位参数。初值来自 2026-12-11 实测标定，闭环本身吸收小误差，可微调。</summary>
    public sealed class PathPlayerConfig
    {
        /// <summary>鼠标移动 1 个计数镜头转多少度（2026-12-11 标定 0.07；正=鼠标右移朝向增大）。</summary>
        public double DegPerCount { get; set; } = 0.07;

        /// <summary>判定到达路点的半径（厘米）。</summary>
        public int ArriveRadiusCm { get; set; } = 300;

        /// <summary>起点门限：开跑时若离首路点超过此距离则拒绝（厘米）。</summary>
        public int StartGateRadiusCm { get; set; } = 5000;

        /// <summary>定位数据超过此毫秒视为陈旧（切图/掉线）。</summary>
        public int PositionStaleMs { get; set; } = 2000;

        /// <summary>朝向数据超过此毫秒视为陈旧（停用转向修正，保直行）。</summary>
        public int HeadingStaleMs { get; set; } = 2000;

        /// <summary>朝向置信度低于此值不使用。</summary>
        public double MinHeadingConfidence { get; set; } = 0.60;

        /// <summary>控制节拍（毫秒）。</summary>
        public int TickMs { get; set; } = 100;

        /// <summary>单次转向注入的鼠标计数上限（小步转：箭头更新有滞后，忌一口气大角度）。</summary>
        public int MaxCountsPerTick { get; set; } = 70;

        /// <summary>注入一次后冷却毫秒：等箭头跟上来再评估，防过冲。</summary>
        public int TurnCooldownMs { get; set; } = 300;

        /// <summary>角度偏差小于此值不注入（死区，粗匹配噪声 ±2°）。</summary>
        public double DeadbandDeg { get; set; } = 6;

        /// <summary>卡住检测窗口（毫秒）：按住 W 期间位移过小则中止。</summary>
        public int StuckWindowMs { get; set; } = 6000;

        /// <summary>卡住检测：窗口内位移小于此值（厘米）判定卡住。</summary>
        public int StuckMinMoveCm { get; set; } = 100;

        /// <summary>定位陈旧超过此毫秒硬中止（一直保直行没意义）。</summary>
        public int PositionStaleAbortMs { get; set; } = 8000;
    }
}
