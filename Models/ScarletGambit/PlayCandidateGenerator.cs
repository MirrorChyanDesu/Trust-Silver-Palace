namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 候选枚举器：对当前手牌全部合法非空子集（张数 ≤ min(UI选牌上限, 手牌数)）逐一做完整牌型识别与计分。
    /// 以 CardId 为单位枚举，不去重相同花色点数；每组都重新执行识别与计分，
    /// 不做固定的"牌型模板"猜测，因此宽容/跳跃/花色合并/全牌计分/万能牌/石头牌等规则全部自然生效。
    /// </summary>
    public sealed class PlayCandidateGenerator
    {
        private readonly ScarletScoreCalculator _calculator;

        public PlayCandidateGenerator(ScarletScoreCalculator calculator)
        {
            _calculator = calculator ?? throw new ArgumentNullException(nameof(calculator));
        }

        public List<PlayCandidate> Generate(PlayDecisionContext ctx, ScarletStrategyOptions options)
        {
            var hand = ctx.State.HandCards;
            int n = hand.Count;
            if (n == 0) return new List<PlayCandidate>();

            int maxCards = Math.Min(Math.Min(options.MaxCardsPerPlay, ctx.UiSelectionLimit <= 0 ? n : ctx.UiSelectionLimit), n);
            if (maxCards <= 0) maxCards = n;

            var results = new List<PlayCandidate>();
            int totalMasks = 1 << n;
            var selected = new List<int>(maxCards);

            for (int mask = 1; mask < totalMasks; mask++)
            {
                int bitCount = System.Numerics.BitOperations.PopCount((uint)mask);
                if (bitCount > maxCards) continue;

                selected.Clear();
                for (int i = 0; i < n; i++)
                    if ((mask & (1 << i)) != 0) selected.Add(i);

                var candidate = EvaluateSubset(ctx, selected);
                if (candidate != null) results.Add(candidate);
            }

            return results;
        }

        private PlayCandidate? EvaluateSubset(PlayDecisionContext ctx, List<int> indices)
        {
            var cardIds = indices.Select(i => ctx.State.HandCards[i].Id).ToList();
            int cardCount = indices.Count;

            double need = ctx.Need;

            // ── 保守下限（WorstCase）──
            var simWorst = ctx.SimulateState();
            var cardsWorst = indices.Select(i => simWorst.HandCards[i]).ToList();
            var rWorst = _calculator.Calculate(simWorst, cardsWorst, ScarletRandomMode.WorstCase);
            if (!rWorst.Valid) return null;

            // ── 期望（Expected）──
            var simExp = ctx.SimulateState();
            var cardsExp = indices.Select(i => simExp.HandCards[i]).ToList();
            var rExpected = _calculator.Calculate(simExp, cardsExp, ScarletRandomMode.Expected);

            // ── 理论上限（BestCase）──
            var simBest = ctx.SimulateState();
            var cardsBest = indices.Select(i => simBest.HandCards[i]).ToList();
            var rBest = _calculator.Calculate(simBest, cardsBest, ScarletRandomMode.BestCase);

            double minScore = rWorst.FinalScore;
            double expectedScore = rExpected.Valid ? rExpected.FinalScore : minScore;
            double maxScore = rBest.Valid ? rBest.FinalScore : expectedScore;

            // 期望口径在展开随机分支时打分可能为非整数，取整后与上下限对齐
            if (minScore > maxScore) (minScore, maxScore) = (maxScore, minScore);
            expectedScore = Math.Clamp(expectedScore, minScore, maxScore);

            bool deterministic = Math.Abs(maxScore - minScore) < 1e-9;
            double total = ctx.TotalScore;
            bool guaranteed = total + minScore >= ctx.TargetScore;
            bool possible = total + maxScore >= ctx.TargetScore;

            double probability;
            if (deterministic) probability = guaranteed ? 1.0 : 0.0;
            else if (guaranteed) probability = 1.0;
            else if (!possible) probability = 0.0;
            else
            {
                // 估算用 ctx.State（未修改）与原始选牌引用
                var originalCards = indices.Select(i => ctx.State.HandCards[i]).ToList();
                probability = _calculator.EstimateClearProbability(ctx.State, originalCards,
                    total, ctx.TargetScore, minScore, expectedScore, maxScore);
            }

            var growth = ScarletGrowthSummary.Diff(ctx.State, simExp);

            return new PlayCandidate
            {
                CardIds = cardIds,
                HandType = rWorst.HandType,
                ExpectedScore = expectedScore,
                MinScore = minScore,
                MaxScore = maxScore,
                ClearProbability = probability,
                GuaranteedClear = guaranteed,
                PossibleClear = possible,
                HasRandomness = !deterministic,
                NeedAfterPlay = Math.Max(0, need - expectedScore),
                Growth = growth,
                RepresentativeResult = rExpected.Valid ? rExpected : rWorst,
            };
        }
    }
}