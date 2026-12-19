using System.Collections.Generic;
using System.Linq;
namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 牌型识别器，逐函数复刻 lc_B_HandRecognizer.lua。
    ///
    /// 确定性说明：Lua 原实现用 pairs(countMap) 遍历点数，遍历顺序未定义；
    /// 多组同点数并存时（如 3+3、三个对子）原实机行为本身不确定。这里统一按"点数从大到小"
    /// 选牌，既保证离线回放/策略评估结果稳定，也与玩家直觉（优先按大牌计分）一致；
    /// 对唯一解的手牌（绝大多数情况）与 Lua 完全等价。
    /// </summary>
    public static class ScarletHandRecognizer
    {
        private const int JokerSplash = 15;
        private const int JokerFourFinger = 18;
        private const int JokerBlurred = 20;
        private const int JokerShortcut = 29;
        private const int JokerVision = 31;

        public struct ModifiedRules
        {
            public bool FourFingerFlush;
            public bool BlurredSuits;
            public bool Shortcut;
        }

        public static ModifiedRules GetModifiedRules(IReadOnlyList<ScarletJoker>? jokers)
        {
            var rules = new ModifiedRules();
            if (jokers == null) return rules;
            foreach (var j in jokers)
            {
                switch (j.JokerType)
                {
                    case JokerFourFinger: rules.FourFingerFlush = true; break;
                    case JokerBlurred: rules.BlurredSuits = true; break;
                    case JokerShortcut: rules.Shortcut = true; break;
                }
            }
            return rules;
        }

        public static bool HasVisionJoker(IReadOnlyList<ScarletJoker>? jokers)
        {
            if (jokers == null) return false;
            for (int i = 0; i < jokers.Count; i++)
                if (jokers[i].JokerType == JokerVision) return true;
            return false;
        }

        public static bool HasSplashJoker(IReadOnlyList<ScarletJoker>? jokers)
        {
            if (jokers == null) return false;
            for (int i = 0; i < jokers.Count; i++)
                if (jokers[i].JokerType == JokerSplash) return true;
            return false;
        }

        /// <summary>对应 IsCardConsideredFace：真 J/Q/K 视为牌面；其余牌仅在持有 Vision(群像) 时视为牌面。</summary>
        public static bool IsCardConsideredFace(ScarletCard? card, IReadOnlyList<ScarletJoker>? jokers)
        {
            if (card == null || !card.IsFaceCard())
                return HasVisionJoker(jokers);
            return true;
        }

        private static int GetMinCardNum(ScarletGambitConfig config, HandType type, int fallback)
            => config.GetHandConfig(type)?.MinCardNum ?? fallback;

        /// <summary>对应 _GetNumber：石块牌/非法点数为 -1。</summary>
        private static int GetNumber(ScarletCard? card)
        {
            if (card == null) return 0;
            if (card.Number <= 0 || card.IsStoneCard()) return -1;
            return card.Number;
        }

        private static Dictionary<int, int> GetNumberCountMap(IReadOnlyList<ScarletCard> cards)
        {
            var map = new Dictionary<int, int>();
            foreach (var card in cards)
            {
                int n = GetNumber(card);
                if (n > 0)
                {
                    int count = map.TryGetValue(n, out int c) ? c : 0;
                    map[n] = Math.Min(count + 1, 5);
                }
            }
            return map;
        }

        /// <summary>确定性遍历顺序：点数从大到小（替代 Lua 未定义的 pairs 顺序）。</summary>
        private static IEnumerable<int> DescendingNumbers(Dictionary<int, int> map)
            => map.Keys.OrderByDescending(k => k);

        private static List<ScarletCard> GetCardsWithNumber(IReadOnlyList<ScarletCard> cards, int number, int? maxCount)
        {
            var result = new List<ScarletCard>();
            foreach (var card in cards)
            {
                if (GetNumber(card) == number)
                {
                    result.Add(card);
                    if (maxCount.HasValue && maxCount.Value <= result.Count) break;
                }
            }
            return result;
        }

        // ───────────────────────── 主入口 ─────────────────────────

        public static HandRecognitionResult? RecognizeHand(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, IReadOnlyList<ScarletJoker>? jokers)
        {
            if (cards == null || cards.Count == 0) return null;

            var rules = GetModifiedRules(jokers);
            var (handType, primaryHandCards) = DetectPrimaryHand(config, cards, rules);
            if (!handType.HasValue) return null;

            var allHandTypes = GetAllContainedHandTypes(config, primaryHandCards, rules);
            if (allHandTypes.Count == 0) allHandTypes.Add(handType.Value);

            var origIdxByCard = new Dictionary<ScarletCard, int>();
            for (int i = 0; i < cards.Count; i++) origIdxByCard[cards[i]] = i + 1;

            List<ScarletCard> scoringCards;
            if (HasSplashJoker(jokers))
            {
                scoringCards = cards.ToList();
            }
            else
            {
                var selected = new HashSet<ScarletCard>(primaryHandCards);
                foreach (var card in cards)
                    if (card.IsStoneCard()) selected.Add(card);
                scoringCards = new List<ScarletCard>();
                foreach (var card in cards)
                    if (selected.Contains(card)) scoringCards.Add(card);
            }

            var indices = new List<int>(scoringCards.Count);
            foreach (var card in scoringCards)
                indices.Add(origIdxByCard[card]);

            return new HandRecognitionResult
            {
                HandType = handType.Value,
                ScoringCards = scoringCards,
                AllHandTypes = allHandTypes,
                ScoringCardOrigIndices = indices,
            };
        }

        public static (HandType? Type, List<ScarletCard> Cards) DetectPrimaryHand(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            var (t, c) = CheckStraightFlush(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckFourOfAKind(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckFullHouse(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckFlush(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckStraight(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckThreeOfAKind(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckTwoPair(config, cards, rules);
            if (t.HasValue) return (t, c);

            (t, c) = CheckPair(config, cards, rules);
            if (t.HasValue) return (t, c);

            return CheckHighCard(config, cards, rules);
        }

        public static List<HandType> GetAllContainedHandTypes(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> scoringCards, ModifiedRules rules)
        {
            var result = new List<HandType>();
            void Add((HandType? Type, List<ScarletCard> Cards) r)
            {
                if (r.Type.HasValue) result.Add(r.Type.Value);
            }

            Add(CheckStraightFlush(config, scoringCards, rules));
            Add(CheckFourOfAKind(config, scoringCards, rules));
            Add(CheckFullHouse(config, scoringCards, rules));
            Add(CheckFlush(config, scoringCards, rules));
            Add(CheckStraight(config, scoringCards, rules));
            Add(CheckThreeOfAKind(config, scoringCards, rules));
            Add(CheckTwoPair(config, scoringCards, rules));
            Add(CheckPair(config, scoringCards, rules));
            return result;
        }

        // ───────────────────────── 各牌型检查 ─────────────────────────

        public static (HandType? Type, List<ScarletCard> Cards) CheckStraightFlush(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.StraightFlush, 5);
            if (rules.FourFingerFlush) minCards = Math.Min(minCards, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var (isStraight, result) = CheckIsStraight(config, cards, rules);
            if (!isStraight) return (null, new List<ScarletCard>());
            var (sameSuit, _) = IsSameSuit(result, rules, minCards);
            if (!sameSuit) return (null, new List<ScarletCard>());

            return (HandType.StraightFlush, result);
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckFourOfAKind(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.FourOfAKind, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var countMap = GetNumberCountMap(cards);
            foreach (int number in DescendingNumbers(countMap))
            {
                if (minCards <= countMap[number])
                    return (HandType.FourOfAKind, GetCardsWithNumber(cards, number, minCards));
            }
            return (null, new List<ScarletCard>());
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckFullHouse(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.FullHouse, 5);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var countMap = GetNumberCountMap(cards);
            int threeNumber = 0, twoNumber = 0;
            foreach (int number in DescendingNumbers(countMap))
            {
                if (threeNumber == 0 && countMap[number] == 3) threeNumber = number;
                if (twoNumber == 0 && countMap[number] == 2) twoNumber = number;
                if (threeNumber != 0 && twoNumber != 0) break;
            }
            if (threeNumber == 0 || twoNumber == 0) return (null, new List<ScarletCard>());

            var result = new List<ScarletCard>();
            foreach (var card in cards)
            {
                int n = GetNumber(card);
                if (n == threeNumber || n == twoNumber) result.Add(card);
            }
            return (HandType.FullHouse, result);
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckFlush(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.Flush, 5);
            if (rules.FourFingerFlush) minCards = Math.Min(minCards, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var (ok, suitCards) = IsSameSuit(cards, rules, minCards);
            return ok ? (HandType.Flush, suitCards) : (null, new List<ScarletCard>());
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckStraight(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.Straight, 5);
            if (rules.FourFingerFlush) minCards = Math.Min(minCards, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var (isStraight, result) = CheckIsStraight(config, cards, rules);
            return isStraight ? (HandType.Straight, result) : (null, new List<ScarletCard>());
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckThreeOfAKind(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.ThreeOfAKind, 3);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var countMap = GetNumberCountMap(cards);
            foreach (int number in DescendingNumbers(countMap))
                if (minCards <= countMap[number])
                    return (HandType.ThreeOfAKind, GetCardsWithNumber(cards, number, minCards));

            return (null, new List<ScarletCard>());
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckTwoPair(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.TwoPair, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var countMap = GetNumberCountMap(cards);
            var pairNumbers = new List<int>();
            foreach (int number in DescendingNumbers(countMap))
                if (countMap[number] >= 2) pairNumbers.Add(number);
            if (pairNumbers.Count < 2) return (null, new List<ScarletCard>());

            var result = new List<ScarletCard>();
            for (int i = 0; i < 2; i++)
                result.AddRange(GetCardsWithNumber(cards, pairNumbers[i], 2));
            return (HandType.TwoPair, result);
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckPair(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.Pair, 2);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var countMap = GetNumberCountMap(cards);
            foreach (int number in DescendingNumbers(countMap))
                if (minCards <= countMap[number])
                    return (HandType.Pair, GetCardsWithNumber(cards, number, minCards));

            return (null, new List<ScarletCard>());
        }

        public static (HandType? Type, List<ScarletCard> Cards) CheckHighCard(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.HighCard, 1);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var result = cards[0];
            foreach (var card in cards)
            {
                int n = GetNumber(card);
                if (n == 1)
                {
                    result = card;
                    break;
                }
                if (n > GetNumber(result)) result = card;
            }
            return (HandType.HighCard, new List<ScarletCard> { result });
        }

        /// <summary>额外保留，主牌型链未调用（与 Lua 一致）：皇家同花顺不被 DetectPrimaryHand 优先识别。</summary>
        public static (HandType? Type, List<ScarletCard> Cards) CheckRoyalFlush(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.RoyalFlush, 5);
            if (rules.FourFingerFlush) minCards = Math.Min(minCards, 4);
            if (cards.Count < minCards) return (null, new List<ScarletCard>());

            var (isStraight, result) = CheckIsStraight(config, cards, rules);
            if (!isStraight) return (null, new List<ScarletCard>());
            var (sameSuit, _) = IsSameSuit(result, rules, minCards);
            if (!sameSuit) return (null, new List<ScarletCard>());

            bool hasTen = false, hasAce = false;
            foreach (var card in result)
            {
                int n = GetNumber(card);
                if (n == 1) hasAce = true;
                if (n == 10) hasTen = true;
            }
            return hasTen && hasAce ? (HandType.RoyalFlush, result) : (null, new List<ScarletCard>());
        }

        // ───────────────────────── 同花判定 ─────────────────────────

        public static (bool Ok, List<ScarletCard> Cards) IsSameSuit(IReadOnlyList<ScarletCard> cards,
            ModifiedRules rules, int? minCount = null)
        {
            if (cards.Count == 0) return (false, new List<ScarletCard>());

            var suitGroups = new Dictionary<int, List<ScarletCard>>();
            var groupOrder = new List<int>();
            var wildcardCards = new List<ScarletCard>();
            int totalSuited = 0;

            foreach (var card in cards)
            {
                if (card.IsStoneCard()) continue;
                if ((int)card.Suit == 0 || card.SuitDismissed())
                {
                    wildcardCards.Add(card);
                }
                else
                {
                    int key = rules.BlurredSuits
                        ? ((card.Suit == CardSuit.Hearts || card.Suit == CardSuit.Spades) ? 1 : 2)
                        : (int)card.Suit;
                    if (!suitGroups.TryGetValue(key, out var group))
                    {
                        group = new List<ScarletCard>();
                        suitGroups[key] = group;
                        groupOrder.Add(key);
                    }
                    group.Add(card);
                    totalSuited++;
                }
            }

            List<ScarletCard>? bestGroup = null;
            int bestCount = 0;
            foreach (int key in groupOrder)
            {
                var g = suitGroups[key];
                if (bestCount < g.Count)
                {
                    bestGroup = g;
                    bestCount = g.Count;
                }
            }

            List<ScarletCard> BuildResult()
            {
                var r = new List<ScarletCard>();
                if (bestGroup != null) r.AddRange(bestGroup);
                r.AddRange(wildcardCards);
                return r;
            }

            if (minCount.HasValue)
            {
                if (minCount.Value <= bestCount + wildcardCards.Count) return (true, BuildResult());
                return (false, new List<ScarletCard>());
            }

            if (bestCount != totalSuited) return (false, new List<ScarletCard>());
            if (totalSuited == 0) return (true, wildcardCards);
            return (true, BuildResult());
        }

        // ───────────────────────── 顺子判定 ─────────────────────────

        private static (bool Ok, List<ScarletCard> Cards) GreedyScan(List<ScarletCard> sortedCards,
            int minCards, int maxGap)
        {
            if (sortedCards.Count < minCards) return (false, new List<ScarletCard>());

            var current = new List<ScarletCard> { sortedCards[0] };
            var best = new List<ScarletCard>(current);
            for (int i = 1; i < sortedCards.Count; i++)
            {
                var prev = current[current.Count - 1];
                var curr = sortedCards[i];
                int gap = GetNumber(curr) - GetNumber(prev);
                if (!(1 <= gap) || !(gap <= maxGap))
                {
                    if (maxGap < gap) current = new List<ScarletCard> { curr };
                }
                else
                {
                    current.Add(curr);
                    if (current.Count > best.Count) best = new List<ScarletCard>(current);
                }
            }

            if (minCards > best.Count) return (false, new List<ScarletCard>());
            return (true, best);
        }

        public static (bool Ok, List<ScarletCard> Cards) CheckIsStraight(ScarletGambitConfig config,
            IReadOnlyList<ScarletCard> cards, ModifiedRules rules)
        {
            int minCards = GetMinCardNum(config, HandType.Straight, 5);
            if (rules.FourFingerFlush) minCards = Math.Min(minCards, 4);
            if (cards.Count < minCards) return (false, new List<ScarletCard>());

            int maxGap = rules.Shortcut ? 2 : 1;

            // 低位扫描：A=1
            var sortedLow = cards.OrderBy(GetNumber).ToList(); // OrderBy 稳定；Lua table.sort 对等值不保证
            var (ok1, result1) = GreedyScan(sortedLow, minCards, maxGap);

            bool hasAce = cards.Any(c => GetNumber(c) == 1);
            bool ok2 = false;
            var result2 = new List<ScarletCard>();
            if (hasAce)
            {
                static int HighNum(ScarletCard c)
                {
                    int n = GetNumber(c);
                    return n == 1 ? 14 : n;
                }

                var sortedHigh = cards.OrderBy(HighNum).ToList();
                var current = new List<ScarletCard> { sortedHigh[0] };
                var best = new List<ScarletCard>(current);
                for (int i = 1; i < sortedHigh.Count; i++)
                {
                    var prev = current[current.Count - 1];
                    var curr = sortedHigh[i];
                    int gap = HighNum(curr) - HighNum(prev);
                    if (!(1 <= gap) || !(gap <= maxGap))
                    {
                        if (maxGap < gap) current = new List<ScarletCard> { curr };
                    }
                    else
                    {
                        current.Add(curr);
                        if (current.Count > best.Count) best = new List<ScarletCard>(current);
                    }
                }

                if (minCards <= best.Count)
                {
                    ok2 = true;
                    result2 = best;
                }
            }

            List<ScarletCard>? result = null;
            if (!ok1 || !ok2)
            {
                if (ok1) result = result1;
                else if (ok2) result = result2;
            }
            else
            {
                result = result1.Count >= result2.Count ? result1 : result2;
            }

            if (result == null) return (false, new List<ScarletCard>());
            if (!rules.FourFingerFlush) return (true, result);

            // 宽容（FourFinger）专属：同点数重复牌按"该花色出现次数更多的牌优先"替换计分牌
            var tbl = new Dictionary<ScarletCard, double>();
            var suitCount = new Dictionary<int, int>();
            foreach (var card in cards)
            {
                if (card.IsStoneCard())
                {
                    tbl[card] = -1;
                }
                else if ((int)card.Suit == 0 || card.SuitDismissed())
                {
                    tbl[card] = double.PositiveInfinity;
                }
                else
                {
                    int key = (int)card.Suit;
                    if (rules.BlurredSuits)
                        key = (key == (int)CardSuit.Hearts || key == (int)CardSuit.Spades) ? 1 : 2;
                    tbl[card] = key;
                    suitCount[key] = (suitCount.TryGetValue(key, out int cnt) ? cnt : 0) + 1;
                }
            }

            var inResult = new HashSet<ScarletCard>(result);
            foreach (var candidate in cards)
            {
                if (inResult.Contains(candidate)) continue;
                for (int i = 0; i < result.Count; i++)
                {
                    if (GetNumber(result[i]) != GetNumber(candidate)) continue;

                    double item = tbl.TryGetValue(candidate, out double v1) ? v1 : 0;
                    double currentSuit = tbl.TryGetValue(result[i], out double v2) ? v2 : 0;
                    double candidateWeight = (item >= int.MinValue && item <= int.MaxValue &&
                                              suitCount.TryGetValue((int)item, out int sc1)) ? sc1 : item;
                    double currentWeight = (currentSuit >= int.MinValue && currentSuit <= int.MaxValue &&
                                            suitCount.TryGetValue((int)currentSuit, out int sc2)) ? sc2 : currentSuit;

                    if (currentWeight < candidateWeight)
                    {
                        inResult.Remove(result[i]);
                        inResult.Add(candidate);
                        result[i] = candidate;
                    }
                    break;
                }
            }

            return (true, result);
        }
    }
}