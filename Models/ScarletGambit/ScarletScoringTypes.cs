namespace TrustSP.Models.ScarletGambit
{
    /// <summary>牌型识别结果：牌型 + 实际计分牌（含被 Splash/石块牌追加进来的牌）+ 包含的全部牌型。</summary>
    public sealed class HandRecognitionResult
    {
        public HandType HandType { get; init; }

        /// <summary>实际参与逐张计分的牌，顺序已按原始出牌顺序重排（与 RecognizeHand 一致）。</summary>
        public IReadOnlyList<ScarletCard> ScoringCards { get; init; } = Array.Empty<ScarletCard>();

        /// <summary>本次手牌包含的所有牌型（首个为主牌型），用于"包含 XX 牌型"类小丑判定。</summary>
        public IReadOnlyList<HandType> AllHandTypes { get; init; } = Array.Empty<HandType>();

        /// <summary>计分牌在原始出牌列表中的 1 基下标（对应 Lua 的 scoringCardOrigIndices）。</summary>
        public IReadOnlyList<int> ScoringCardOrigIndices { get; init; } = Array.Empty<int>();
    }

    /// <summary>计分阶段枚举，顺序与 Lua ScoreSteps.CurrentPhase 一致。</summary>
    public enum ScorePhase
    {
        Recognize,
        Setup,
        BaseScore,
        CardModify,
        PerCard,
        PerHeld,
        PerJoker,
        AfterScore,
    }

    public enum ScoreStepType
    {
        HandRecognized,
        CardPopUp,
        CardRetrigger,
        CardChips,
        CardBonusBuff,
        CardStoneBuff,
        CardMultBuff,
        CardGlassMult,
        CardLuckyMult,
        CardLuckyMoney,
        CardEditionChips,
        CardEditionMult,
        CardEditionMultMul,
        CardGlassShatter,
        HeldCardEffect,
        JokerSetup,
        JokerBeforeScore,
        JokerCardChips,
        JokerCardMult,
        JokerCardMultMul,
        JokerChips,
        JokerMult,
        JokerMultMul,
        JokerAfterScore,
        JokerHeldEffect,
        JokerEditionChips,
        JokerEditionMult,
        JokerEditionMultMul,
        JokerGrowUp,
        HandLevelUp,
        FinalScore,
        Note,
    }

    /// <summary>一条计分流水记录，用于回放/离线核对（对应 ScoreSteps 的 Push）。</summary>
    public sealed class ScoreStep
    {
        public ScorePhase Phase { get; init; }
        public ScoreStepType Type { get; init; }
        public int? JokerIndex { get; init; }
        public int? CardIndex { get; init; }
        public string? CardId { get; init; }
        public HandType? HandType { get; init; }
        public double ChipsDelta { get; init; }
        public double MultDelta { get; init; }
        public double MultFactor { get; init; } = 1.0;
        public double MoneyBonus { get; init; }
        public string Label { get; init; } = string.Empty;
        public double? FinalChips { get; init; }
        public double? FinalMult { get; init; }
        public double? FinalScore { get; init; }
    }

    /// <summary>一次完整计分的结果。FinalScore 为按实机规则 floor 后的最终得分。</summary>
    public sealed class ScoreResult
    {
        public bool Valid { get; init; }
        public string? Error { get; init; }
        public HandType HandType { get; init; }
        public HandRecognitionResult? Recognition { get; init; }
        public double BaseChips { get; init; }
        public double BaseMult { get; init; }
        public double TotalChips { get; init; }
        public double TotalMult { get; init; }
        public double RawScore { get; init; }
        public double FinalScore { get; init; }
        public IReadOnlyList<ScoreStep> Steps { get; init; } = Array.Empty<ScoreStep>();
        public IReadOnlyList<string> ScoringCardIds { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> PlayedCardIds { get; init; } = Array.Empty<string>();

        public static ScoreResult Invalid(string error) => new() { Valid = false, Error = error };
    }

    /// <summary>计分过程中传递给小丑/卡牌钩子的上下文，对应 BuildScoringContext 返回的 ctx。</summary>
    public sealed class ScoringContext
    {
        public ScarletGambitConfig Config { get; init; } = null!;
        public ScarletGameState State { get; init; } = null!;

        /// <summary>实际计分牌（ctx.cards）。</summary>
        public IReadOnlyList<ScarletCard> Cards { get; set; } = Array.Empty<ScarletCard>();

        /// <summary>本次打出的全部牌（ctx.playCards），包含不参与计分的牌。</summary>
        public IReadOnlyList<ScarletCard> PlayCards { get; set; } = Array.Empty<ScarletCard>();

        public IReadOnlyList<HandType> AllHandTypes { get; set; } = Array.Empty<HandType>();

        public HandType HandType { get; set; }

        public ScarletRandomMode RandomMode { get; set; }

        public ScarletCard? Card { get; set; }
        public int CardIndex { get; set; }
        public int JokerIndex { get; set; }

        public double CurrentChips { get; set; }
        public double TotalChips { get; set; }
        public double TotalMult { get; set; }
        public double Score { get; set; }

        /// <summary>本次计分中幸运牌触发次数（Expected 口径为期望值），供 LuckyTriggerJoker 使用。</summary>
        public double LuckyTriggerCount { get; set; }

        /// <summary>随机分支枚举时由计算器注入：MagicJoker 给每张未强化计分牌依次分配的强化类型。</summary>
        public IReadOnlyList<PokerBuffType>? ForcedMagicBuffs { get; set; }

        public bool ContainsHandType(HandType type)
        {
            for (int i = 0; i < AllHandTypes.Count; i++)
                if (AllHandTypes[i] == type) return true;
            return false;
        }
    }
}