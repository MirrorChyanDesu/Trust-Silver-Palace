using System.Linq;
namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 可克隆的对局模拟状态（对应 lc_B_GameManager 里参与计分/结算的字段子集）。
    /// 策略对每个候选组合都克隆一份本状态再跑计分，从而在不污染真实快照的前提下
    /// 得到"本手得分 + 成长变化 + 随机口径上下限"。
    /// </summary>
    public sealed class ScarletGameState
    {
        /// <summary>牌堆剩余牌（不含手牌/已打出/已弃）。</summary>
        public List<ScarletCard> DeckCards { get; set; } = new();

        /// <summary>当前手牌（计分时包含本次打出的牌：Lua 在 CalculateScore 之后才从 HandCards 移除）。</summary>
        public List<ScarletCard> HandCards { get; set; } = new();

        /// <summary>本回合此前已打出的牌（不含本次出牌）。</summary>
        public List<ScarletCard> PlayedCards { get; set; } = new();

        /// <summary>本回合已弃的牌。</summary>
        public List<ScarletCard> DiscardPile { get; set; } = new();

        /// <summary>知情者槽位（按顺序结算，顺序影响倍率连乘/累加结果）。</summary>
        public List<ScarletJoker> Jokers { get; set; } = new();

        /// <summary>九种实装牌型的等级，缺省 1。</summary>
        public Dictionary<HandType, int> HandLevels { get; set; } = CreateDefaultHandLevels();

        /// <summary>当前剩余出牌次数（计分时是出牌前数值：Acrobat 等小丑按此判断）。</summary>
        public int HandsRemaining { get; set; } = 4;

        public int DiscardsRemaining { get; set; } = 4;

        public double TargetScore { get; set; }

        public double TotalScore { get; set; }

        public double LastScoreAchieved { get; set; }

        public double CurrentMoney { get; set; }

        /// <summary>本次商店阶段刷新次数（RefreshStronger2 需要）。</summary>
        public int ShopRefreshCount { get; set; }

        /// <summary>全牌组总张数，对应 GameManager:GetAllDeckCardsCount。</summary>
        public int GetAllDeckCardsCount()
            => DeckCards.Count + HandCards.Count + PlayedCards.Count + DiscardPile.Count;

        public int GetHandLevel(HandType type)
            => HandLevels.TryGetValue(type, out int lv) && lv > 0 ? lv : 1;

        public void UpgradeHand(HandType type)
        {
            HandLevels[type] = GetHandLevel(type) + 1;
        }

        public static Dictionary<HandType, int> CreateDefaultHandLevels()
        {
            var map = new Dictionary<HandType, int>();
            foreach (HandType t in Enum.GetValues(typeof(HandType)))
            {
                if (t == HandType.RoyalFlush) continue;
                map[t] = 1;
            }
            return map;
        }

        /// <summary>把另一份模拟状态的内容复制进当前对象（用于随机分支平均后回写代表状态）。</summary>
        public void CopyFrom(ScarletGameState other)
        {
            DeckCards = other.DeckCards.Select(c => c.Clone()).ToList();
            HandCards = other.HandCards.Select(c => c.Clone()).ToList();
            PlayedCards = other.PlayedCards.Select(c => c.Clone()).ToList();
            DiscardPile = other.DiscardPile.Select(c => c.Clone()).ToList();
            Jokers = other.Jokers.Select(j => j.Clone()).ToList();
            HandLevels = new Dictionary<HandType, int>(other.HandLevels);
            HandsRemaining = other.HandsRemaining;
            DiscardsRemaining = other.DiscardsRemaining;
            TargetScore = other.TargetScore;
            TotalScore = other.TotalScore;
            LastScoreAchieved = other.LastScoreAchieved;
            CurrentMoney = other.CurrentMoney;
            ShopRefreshCount = other.ShopRefreshCount;
        }

        /// <summary>
        /// 深拷贝：卡牌与知情者都是可变对象（强化被吞、玻璃破碎、成长累加），
        /// 候选评估之间必须完全隔离，否则前一个候选的成长会污染后一个候选。
        /// </summary>
        public ScarletGameState Clone() => new()
        {
            DeckCards = DeckCards.Select(c => c.Clone()).ToList(),
            HandCards = HandCards.Select(c => c.Clone()).ToList(),
            PlayedCards = PlayedCards.Select(c => c.Clone()).ToList(),
            DiscardPile = DiscardPile.Select(c => c.Clone()).ToList(),
            Jokers = Jokers.Select(j => j.Clone()).ToList(),
            HandLevels = new Dictionary<HandType, int>(HandLevels),
            HandsRemaining = HandsRemaining,
            DiscardsRemaining = DiscardsRemaining,
            TargetScore = TargetScore,
            TotalScore = TotalScore,
            LastScoreAchieved = LastScoreAchieved,
            CurrentMoney = CurrentMoney,
            ShopRefreshCount = ShopRefreshCount,
        };
    }
}