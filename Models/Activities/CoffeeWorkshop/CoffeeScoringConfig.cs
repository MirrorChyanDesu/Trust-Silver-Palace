using System.Collections.Generic;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 咖啡工坊计分/研磨参数配置（从解包规则表 P_CoffeeConfig 还原）。
    /// v1 只存档不用：出杯越快越好、连击不断比单杯完美更重要。
    /// v2 计分策略钩子从这里取值——当前主流程不做计分优化，先跑通。
    /// 数据来源：jiebao/export/咖啡工坊/规则JSON/p_coffeeconfig.json + 咖啡工坊玩法规则.md
    /// </summary>
    public static class CoffeeScoringConfig
    {
        // ── 研磨 QTE 停点判定（v1 已用于 HeatControlService 会话控制）──
        /// <summary>指针目标停点(ms)。</summary>
        public const int GrindExactTimeMs = 2000;
        /// <summary>完美区 ±(ms)。</summary>
        public const int GrindGreatZoneMs = 100;
        /// <summary>良好区 ±(ms)。</summary>
        public const int GrindGoodZoneMs = 500;
        /// <summary>研磨全程硬上限(ms) = 会话 5000ms 来源。</summary>
        public const int GrindMaxTimeMs = 5000;
        /// <summary>指针移动速度倍率。</summary>
        public const double GrindSpeed = 1.5;

        // ── 时间评分倍率（v2 钩子）：剩余时间比例 → 分数倍率 ──
        // 规则原文：20=0.6 # 70=1 # 100=1.2
        public static readonly IReadOnlyList<TimeTier> TimeTiers = new[]
        {
            new TimeTier(20, 0.6),
            new TimeTier(70, 1.0),
            new TimeTier(100, 1.2),
        };

        // ── 连击 Fever（v2 钩子）──
        /// <summary>连续几单触发 Fever。</summary>
        public const int FeverTriggerCount = 3;
        /// <summary>每层连击加分倍率 (+10%)。</summary>
        public const double FeverStackMultiplier = 0.1;
        /// <summary>Fever 倍率封顶。</summary>
        public const double FeverMaxMultiplier = 1.5;

        /// <summary>
        /// v2 计分公式（当前不启用）：
        ///   score = 基础分 × 时间倍率(剩余%) × Fever倍率(连击层数,封顶1.5) + 加时奖励
        /// 策略：出杯越快越好（吃满 1.2 倍）、连击不断比单杯完美更重要。
        /// </summary>
        public readonly struct TimeTier
        {
            public TimeTier(int remainPercent, double multiplier)
            {
                RemainPercent = remainPercent;
                Multiplier = multiplier;
            }
            public int RemainPercent { get; }
            public double Multiplier { get; }
        }
    }
}
