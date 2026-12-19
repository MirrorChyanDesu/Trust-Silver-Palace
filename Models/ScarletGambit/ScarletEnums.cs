namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 花色枚举，数值与 Lua 枚举 EBalatroPorkerSuit 保持一致（1 黑桃 / 2 红桃 / 3 方块 / 4 梅花）。
    /// 数值直接对应 p_balatroconst / 卡牌数据，不依赖任何界面表现。
    /// </summary>
    public enum CardSuit
    {
        Spades = 1,
        Hearts = 2,
        Diamonds = 3,
        Clubs = 4,
    }

    /// <summary>
    /// 牌面强化类型，数值与 EBalatroPorkerBuff 对齐。
    /// 建模为可空枚举：null 表示无强化（Lua 中 BuffType = nil）。
    /// </summary>
    public enum PokerBuffType
    {
        MultCard = 1,
        BonusCard = 2,
        WildCard = 3,
        GlassCard = 4,
        SteelCard = 5,
        GoldCard = 6,
        LuckyCard = 7,
        StoneCard = 8,
    }

    /// <summary>
    /// 牌型枚举，数值与 EBalatroPorkerHand / c_balatrohandstable.Type 对齐。
    /// 1~3 对应表内未实装的 FlushFive / FlushHouse / FiveOfAKind（识别器内仅作完整性保留，不进主牌型链）。
    /// </summary>
    public enum HandType
    {
        RoyalFlush = 0,
        FlushFive = 1,
        FlushHouse = 2,
        FiveOfAKind = 3,
        StraightFlush = 4,
        FourOfAKind = 5,
        FullHouse = 6,
        Flush = 7,
        Straight = 8,
        ThreeOfAKind = 9,
        TwoPair = 10,
        Pair = 11,
        HighCard = 12,
    }

    /// <summary>
    /// 版本/镀层枚举，数值与 EBalatroJokerEdition 对齐（1 普通 / 2 闪箔 / 3 全息 / 4 多彩 / 5 负片）。
    /// 卡牌上 0 表示无版本；Joker 默认 1。
    /// </summary>
    public enum JokerEdition
    {
        Normal = 1,
        Foil = 2,
        Holographic = 3,
        Polychrome = 4,
        Negative = 5,
    }

    /// <summary>
    /// 随机效果处理口径：
    /// WorstCase  = 所有随机判定取最不利结果（保守下限）；
    /// Expected   = 按概率取期望值；
    /// BestCase   = 所有随机判定取最有利结果（理论上限）。
    /// 用于同一候选分别计算下限 / 期望 / 上限，策略层据此判断"确定过线 / 可能过线"。
    /// </summary>
    public enum ScarletRandomMode
    {
        WorstCase,
        Expected,
        BestCase,
    }

    /// <summary>策略给出的目标可达性结论。</summary>
    public enum ReachabilityStatus
    {
        /// <summary>存在确定性过线组合（保守下限即可过线）。</summary>
        GuaranteedClear,
        /// <summary>没有确定过线，但存在依赖随机效果可能过线的组合。</summary>
        PossibleClear,
        /// <summary>当前手牌无论如何都过不了线，但还有后续出牌次数。</summary>
        CannotClearNow,
        /// <summary>剩余出牌次数已不足以在当前回合内过线。</summary>
        InsufficientHands,
    }

    /// <summary>卡牌点数与花色的纯文本辅助，日志与界面复用。</summary>
    public static class ScarletCardText
    {
        private static readonly string[] NumberNames =
            { "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" };

        private static readonly string[] SuitNames = { "黑桃", "红桃", "方块", "梅花" };

        public static string GetNumberName(int number)
            => number >= 1 && number <= 13 ? NumberNames[number - 1] : "?";

        public static string GetSuitName(CardSuit suit)
            => suit >= CardSuit.Spades && suit <= CardSuit.Clubs ? SuitNames[(int)suit - 1] : "?";

        /// <summary>可达性状态的中文描述，日志与界面统一口径。</summary>
        public static string GetReachabilityText(ReachabilityStatus status) => status switch
        {
            ReachabilityStatus.GuaranteedClear => "确定过线",
            ReachabilityStatus.PossibleClear => "可能过线",
            ReachabilityStatus.CannotClearNow => "当前无法过线",
            ReachabilityStatus.InsufficientHands => "剩余次数不足",
            _ => "未知",
        };

        public static string GetHandTypeName(HandType type) => type switch
        {
            HandType.StraightFlush => "同花顺",
            HandType.FourOfAKind => "四条",
            HandType.FullHouse => "葫芦",
            HandType.Flush => "同花",
            HandType.Straight => "顺子",
            HandType.ThreeOfAKind => "三条",
            HandType.TwoPair => "两对",
            HandType.Pair => "对子",
            HandType.HighCard => "高牌",
            HandType.FiveOfAKind => "五条",
            HandType.FlushHouse => "同花葫芦",
            HandType.FlushFive => "同花五条",
            HandType.RoyalFlush => "皇家同花顺",
            _ => "未知",
        };
    }
}