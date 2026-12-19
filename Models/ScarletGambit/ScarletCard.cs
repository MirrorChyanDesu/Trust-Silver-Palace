using System.Collections.Generic;
using System.Linq;
namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 一张扑克牌的纯数据模型，字段与 lc_B_Poker 一一对应。
    /// CardId 是自动出牌链路里的稳定身份标识：相同花色点数的牌必须可区分，
    /// 策略只返回 CardId，点击坐标由执行器在出牌前按最新手牌位置重新映射。
    /// </summary>
    public sealed class ScarletCard
    {
        /// <summary>稳定身份标识（识别器/模拟牌堆分配，策略与执行器之间只传这个值）。</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>点数：1=A，11=J，12=Q，13=K。</summary>
        public int Number { get; set; }

        public CardSuit Suit { get; set; } = CardSuit.Spades;

        /// <summary>强化类型；null 表示无强化。</summary>
        public PokerBuffType? BuffType { get; set; }

        /// <summary>强化附加值（当前规则下未参与计分，保留原始字段以便与存档一致）。</summary>
        public double BuffValue { get; set; }

        /// <summary>版本：0=无，1=普通，2=闪箔(Foil)，3=全息(Holographic)，4=多彩(Polychrome)。</summary>
        public int Edition { get; set; }

        public int Seal { get; set; }

        public double ExtraBonus { get; set; }

        /// <summary>玻璃牌击碎标记：仅在本次计分模拟中有效。</summary>
        public bool IsBroken { get; set; }

        /// <summary>
        /// Expected 口径下玻璃牌本张已计分触发带来的期望击碎权重（每次触发按 breakChance/100 累加）。
        /// 该字段只服务于"依赖击碎数的小丑"的期望计分，不改变 IsBroken 的重触发语义。
        /// </summary>
        public double GlassBreakExpectedWeight { get; set; }

        public bool IsStoneCard() => BuffType == PokerBuffType.StoneCard;

        public bool SuitDismissed() => BuffType == PokerBuffType.WildCard;

        public bool IsFaceCard() => Number >= 11 && Number <= 13;

        /// <summary>与 Lua GetCardChipValue 一致：A=11，2~10=点数，J/Q/K=10。</summary>
        public double GetCardChipValue()
        {
            if (Number == 1) return 11;
            if (Number >= 2 && Number <= 10) return Number;
            return Number > 0 ? 10 : 0;
        }

        public void ApplyBuff(PokerBuffType buffType, double buffValue = 0)
        {
            BuffType = buffType;
            BuffValue = buffValue;
        }

        public void RemoveBuff()
        {
            BuffType = null;
            BuffValue = 0;
        }

        public string GetFullName()
        {
            string suit = BuffType == PokerBuffType.WildCard
                ? "万能牌"
                : ScarletCardText.GetSuitName(Suit);
            return suit + ScarletCardText.GetNumberName(Number);
        }

        public ScarletCard Clone() => new()
        {
            Id = Id,
            Number = Number,
            Suit = Suit,
            BuffType = BuffType,
            BuffValue = BuffValue,
            Edition = Edition,
            Seal = Seal,
            ExtraBonus = ExtraBonus,
            IsBroken = IsBroken,
            GlassBreakExpectedWeight = GlassBreakExpectedWeight,
        };

        /// <summary>
        /// 筹码贡献，对应 lc_B_Poker:GetChipContribution。
        /// 强化参数全部来自配置表：Bonus 牌用 GameConstants.BonusCardChips，石块牌用强化表 Param[0]（回退 50）。
        /// </summary>
        public double GetChipContribution(ScarletGambitConfig config)
        {
            if (BuffType == PokerBuffType.BonusCard)
                return GetCardChipValue() + config.GameConstants.BonusCardChips;

            if (BuffType != PokerBuffType.StoneCard)
                return GetCardChipValue();

            double chip = 50;
            var p = config.GetBuffParam(PokerBuffType.StoneCard);
            if (p != null && p.Length > 0) chip = p[0];
            return chip;
        }

        /// <summary>
        /// 倍率贡献，对应 lc_B_Poker:GetMultContribution。
        /// mode 决定随机效果（玻璃击碎、幸运牌触发）的取值口径：
        ///  - WorstCase：幸运不触发、玻璃不碎；
        ///  - Expected ：幸运按概率折算期望倍率/金币，并把期望触发次数记入期望击碎权重；
        ///  - BestCase ：幸运必触发、玻璃必碎。
        /// </summary>
        public CardMultContribution GetMultContribution(ScarletGambitConfig config, double currentMult, ScarletRandomMode mode)
        {
            if (BuffType == PokerBuffType.MultCard)
            {
                double multDelta = 4;
                var p = config.GetBuffParam(PokerBuffType.MultCard);
                if (p != null && p.Length > 0) multDelta = p[0];
                return new CardMultContribution
                {
                    NewMult = currentMult + multDelta,
                    MultDelta = multDelta,
                    MultFactor = 1.0,
                    ContribType = CardMultContribType.MultCard,
                };
            }

            if (BuffType == PokerBuffType.GlassCard)
            {
                double factor = 2.0;
                double breakChance = config.GameConstants.GlassCardBreakChance;
                var p = config.GetBuffParam(PokerBuffType.GlassCard);
                if (p != null && p.Length > 0) factor = p[0];
                if (p != null && p.Length > 1) breakChance = p[1];

                if (mode == ScarletRandomMode.BestCase)
                {
                    IsBroken = true;
                }
                else if (mode == ScarletRandomMode.Expected)
                {
                    // 期望口径：不置 IsBroken（不能影响重触发/破碎步），用权重给依赖击碎数的小丑折算期望
                    GlassBreakExpectedWeight += breakChance / 100.0;
                }

                return new CardMultContribution
                {
                    NewMult = currentMult * factor,
                    MultDelta = 0,
                    MultFactor = factor,
                    ContribType = CardMultContribType.GlassCard,
                };
            }

            if (BuffType != PokerBuffType.LuckyCard)
            {
                return new CardMultContribution
                {
                    NewMult = currentMult,
                    MultDelta = 0,
                    MultFactor = 1.0,
                    ContribType = CardMultContribType.None,
                };
            }

            // 配置在加载阶段已把 "2000=20"/"700=20" 解析为 [概率, 奖励] 四个数值
            double multChance = 2000, multBonus = 20, moneyChance = 700, moneyBonus = 20;
            var lp = config.GetBuffParam(PokerBuffType.LuckyCard);
            if (lp != null && lp.Length >= 4)
            {
                multChance = lp[0];
                multBonus = lp[1];
                moneyChance = lp[2];
                moneyBonus = lp[3];
            }

            double delta = 0, moneyReward = 0, expectedTriggers = 0;
            switch (mode)
            {
                case ScarletRandomMode.WorstCase:
                    break;
                case ScarletRandomMode.BestCase:
                    delta = multBonus;
                    moneyReward = moneyBonus;
                    expectedTriggers = 2;
                    break;
                case ScarletRandomMode.Expected:
                    delta = multBonus * (multChance / 10000.0);
                    moneyReward = moneyBonus * (moneyChance / 10000.0);
                    expectedTriggers = (multChance + moneyChance) / 10000.0;
                    break;
            }

            if (delta > 0 || moneyReward > 0)
            {
                return new CardMultContribution
                {
                    NewMult = currentMult + delta,
                    MultDelta = delta,
                    MultFactor = 1.0,
                    ContribType = CardMultContribType.LuckyCard,
                    MoneyBonus = moneyReward,
                    LuckyExpectedTriggers = expectedTriggers,
                };
            }

            return new CardMultContribution
            {
                NewMult = currentMult,
                MultDelta = 0,
                MultFactor = 1.0,
                ContribType = CardMultContribType.None,
            };
        }

        }

    public enum CardMultContribType
    {
        None,
        MultCard,
        GlassCard,
        LuckyCard,
    }

    public struct CardMultContribution
    {
        public double NewMult;
        public double MultDelta;
        public double MultFactor;
        public CardMultContribType ContribType;
        public double MoneyBonus;
        public double LuckyExpectedTriggers;
    }
}