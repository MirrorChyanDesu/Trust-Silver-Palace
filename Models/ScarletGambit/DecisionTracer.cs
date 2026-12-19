using System.Text;

namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 决策追踪器：把输入状态快照、候选总数、前十候选、最终选择与理由固化为可回放记录。
    /// 只做纯数据组装，不写文件、不依赖界面；对账字段由 RoundCoordinator 后续补填。
    /// </summary>
    public static class DecisionTracer
    {
        public static DecisionTraceRecord Build(PlayDecisionContext ctx,
            IReadOnlyList<PlayCandidate> allCandidates,
            IReadOnlyList<PlayCandidate> orderedTop,
            PlayCandidate chosen,
            string reason,
            int topCount)
        {
            var handText = new StringBuilder();
            foreach (var c in ctx.State.HandCards)
            {
                if (handText.Length > 0) handText.Append("  ");
                handText.Append(c.GetFullName()).Append('(').Append(c.Id);
                if (c.BuffType.HasValue) handText.Append(",Buff=").Append((int)c.BuffType.Value);
                if (c.Edition != 0) handText.Append(",Ed=").Append(c.Edition);
                handText.Append(')');
            }

            var jokerText = new StringBuilder();
            foreach (var j in ctx.State.Jokers)
            {
                if (jokerText.Length > 0) jokerText.Append(" | ");
                jokerText.Append(j.ConfigTypeName).Append("#").Append(j.JokerId).Append(" Ed=").Append((int)j.Edition);
                if (j.MultMultiplier > 1.0 + 1e-9) jokerText.Append(" x").Append(j.MultMultiplier.ToString("0.###"));
                if (Math.Abs(j.Mult) > 1e-9) jokerText.Append(" +").Append(j.Mult.ToString("0.###")).Append("M");
                if (Math.Abs(j.Chips) > 1e-9) jokerText.Append(" +").Append(j.Chips.ToString("0.###")).Append("C");
            }

            var levelText = string.Join(", ",
                ctx.State.HandLevels.OrderBy(kv => (int)kv.Key)
                    .Select(kv => $"{ScarletCardText.GetHandTypeName(kv.Key)} Lv{kv.Value}"));

            int take = Math.Max(0, Math.Min(topCount, orderedTop.Count));
            return new DecisionTraceRecord
            {
                RuleVersion = ctx.RuleVersion,
                ConfigFingerprint = ctx.ConfigFingerprint,
                StateVersion = ctx.StateVersion,
                FieldId = ctx.FieldId,
                RoundIndex = ctx.RoundIndex,
                TargetScore = ctx.TargetScore,
                TotalScore = ctx.TotalScore,
                Need = ctx.Need,
                HandsRemaining = ctx.HandsRemaining,
                HandText = handText.ToString(),
                JokerText = jokerText.ToString(),
                HandLevelText = levelText,
                TotalCandidateCount = allCandidates.Count,
                TopCandidates = orderedTop.Take(take).ToList(),
                SelectedCardIds = chosen.CardIds,
                Reason = reason,
                PredictedScore = chosen.ExpectedScore,
            };
        }
    }
}