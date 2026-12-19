namespace TrustSP.Models.ScarletGambit
{
    /// <summary>一次目标可达性评估的汇总结果。</summary>
    public sealed class TargetEvaluation
    {
        public double Need { get; init; }
        public double MaxScoreThisHand { get; init; }
        public double BestExpectedScore { get; init; }
        public int HandsRemaining { get; init; }
        public bool HasGuaranteedClear { get; init; }
        public bool HasPossibleClear { get; init; }
        public ReachabilityStatus Status { get; init; }
        public bool InsufficientHandsRisk { get; init; }
        public double GapAfterBestPlay { get; init; }
        public double GapAfterBestPossible { get; init; }
    }

    /// <summary>
    /// 目标可达性检查：每次出牌前给出尚需分数、本手最高得分、出牌后缺口、剩余次数及可达性结论。
    /// 随机补牌意味着不能承诺整回合必胜，因此只输出"确定/可能/当前无法/次数不足"四档，
    /// 不把未知的后续手牌当成确定结果。
    /// </summary>
    public static class TargetEvaluator
    {
        public static TargetEvaluation Evaluate(PlayDecisionContext ctx, IReadOnlyList<PlayCandidate> candidates)
        {
            double need = ctx.Need;
            double maxScore = 0, bestExpected = 0;
            bool guaranteed = false, possible = false;

            foreach (var c in candidates)
            {
                if (c.MaxScore > maxScore) maxScore = c.MaxScore;
                if (c.ExpectedScore > bestExpected) bestExpected = c.ExpectedScore;
                if (c.GuaranteedClear) guaranteed = true;
                if (ctx.TotalScore + c.MaxScore >= ctx.TargetScore) possible = true;
            }

            // "剩余次数不足"：即便每手都打出当前理论最高分也填不满缺口
            bool insufficient = !guaranteed && !possible && maxScore * Math.Max(1, ctx.HandsRemaining) < need;

            ReachabilityStatus status;
            if (guaranteed) status = ReachabilityStatus.GuaranteedClear;
            else if (possible) status = ReachabilityStatus.PossibleClear;
            else if (insufficient || ctx.HandsRemaining <= 1) status = ReachabilityStatus.InsufficientHands;
            else status = ReachabilityStatus.CannotClearNow;

            return new TargetEvaluation
            {
                Need = need,
                MaxScoreThisHand = maxScore,
                BestExpectedScore = bestExpected,
                HandsRemaining = ctx.HandsRemaining,
                HasGuaranteedClear = guaranteed,
                HasPossibleClear = possible,
                Status = status,
                InsufficientHandsRisk = insufficient,
                GapAfterBestPlay = Math.Max(0, need - bestExpected),
                GapAfterBestPossible = Math.Max(0, need - maxScore),
            };
        }
    }
}