using System.Collections.Generic;
using System.Linq;
namespace TrustSP.Models.ScarletGambit
{
    /// <summary>
    /// 计分流水线，逐阶段复刻 lc_B_ScoreCalculator:CalculateWithSteps：
    /// Recognize → Setup → BaseScore → CardModify → PerCard → PerHeld → PerJoker → AfterScore → floor。
    ///
    /// 随机分支（SpaceJoker 升级判定、MagicJoker 附加强化）在 Calculate 外层按 ScarletRandomMode 展开：
    ///  - WorstCase：全部取最不利结果；
    ///  - BestCase ：全部取最有利结果；
    ///  - Expected ：按概率对多场景做加权平均（场景数量有上限，超出时退化为同类型整体枚举，仍保留标注）。
    /// 传入的 state 会被本次计分真实修改（成长/强化/等级变化），调用方需要隔离时自行 Clone。
    /// </summary>
    public sealed class ScarletScoreCalculator
    {
        private const int MaxMagicCombinations = 512;

        private readonly ScarletGambitConfig _config;

        public ScarletScoreCalculator(ScarletGambitConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// 对 state 中选出的 playCards 计分。playCards 必须是 state.HandCards 中的对象（按引用）。
        /// 返回分数（FinalScore 已按 Lua PlayCards 的 math.floor 取整；Expected 场景下为期望值，可能为小数）。
        /// </summary>
        public ScoreResult Calculate(ScarletGameState state, IReadOnlyList<ScarletCard> playCards, ScarletRandomMode mode)
        {
            if (playCards == null || playCards.Count == 0)
                return ScoreResult.Invalid("未选择任何手牌");

            var probe = ScarletHandRecognizer.RecognizeHand(_config, playCards, state.Jokers);
            if (probe == null)
                return ScoreResult.Invalid("未识别到有效牌型");

            if (mode != ScarletRandomMode.Expected)
            {
                bool spaceUpgrade = mode == ScarletRandomMode.BestCase;
                return EvaluateSingle(state, playCards, mode, spaceUpgrade, null);
            }

            // ── Expected：展开 SpaceJoker / MagicJoker 的随机分支 ──
            var spaceScenarios = BuildSpaceScenarios(state);
            var magicScenarios = BuildMagicScenarios(state, probe);
            if (spaceScenarios.Count == 1 && magicScenarios.Count == 1)
                return EvaluateSingle(state, playCards, mode, spaceScenarios[0].Upgrade, magicScenarios[0].Buffs);

            double totalWeight = 0;
            double weightedFinal = 0;
            double weightedRaw = 0;
            ScoreResult? representative = null;
            ScarletGameState? repState = null;
            double repWeight = -1;
            int totalScenarios = 0;
            bool magicTruncated = magicScenarios.Count == 1 && magicScenarios[0].Buffs == null &&
                                  state.Jokers.Any(j => j.JokerType == 69) && magicScenarios[0].Approximate;

            foreach (var sp in spaceScenarios)
            {
                foreach (var mg in magicScenarios)
                {
                    var sim = state.Clone();
                    var simCards = MapPlayCards(state, sim, playCards);
                    var r = EvaluateSingle(sim, simCards, mode, sp.Upgrade, mg.Buffs);
                    totalScenarios++;
                    if (!r.Valid) continue;

                    double w = sp.Weight * mg.Weight;
                    totalWeight += w;
                    weightedFinal += w * r.FinalScore;
                    weightedRaw += w * r.RawScore;
                    if (w > repWeight)
                    {
                        repWeight = w;
                        representative = r;
                        repState = sim;
                    }
                }
            }

            if (representative == null || totalWeight <= 0)
                return ScoreResult.Invalid("随机期望计算失败：没有有效场景");

            state.CopyFrom(repState!);
            var steps = representative.Steps.ToList();
            steps.Add(new ScoreStep
            {
                Phase = ScorePhase.AfterScore,
                Type = ScoreStepType.Note,
                Label = $"期望口径：{totalScenarios} 个随机分支加权平均，期望得分={weightedFinal:0.###}" +
                        (magicTruncated ? "（Magic 分支超过上限，已按同类整体枚举近似）" : string.Empty),
            });

            return new ScoreResult
            {
                Valid = true,
                HandType = representative.HandType,
                Recognition = representative.Recognition,
                BaseChips = representative.BaseChips,
                BaseMult = representative.BaseMult,
                TotalChips = representative.TotalChips,
                TotalMult = representative.TotalMult,
                RawScore = weightedRaw,
                FinalScore = weightedFinal,
                Steps = steps,
                ScoringCardIds = representative.ScoringCardIds,
                PlayedCardIds = representative.PlayedCardIds,
            };
        }

        /// <summary>
        /// 过线概率估计：确定性候选返回 0/1。Space/Magic 这类离散分支按真实概率权重精确求和；
        /// 含幸运牌时触发次数组合呈二项分布，为控制候选枚举开销退化到 [下限,上限] 区间内的线性插值估计。
        /// （概率只用于"没有确定过线组合"时排序，以及判断是否可能过线。）
        /// </summary>
        public double EstimateClearProbability(ScarletGameState state, IReadOnlyList<ScarletCard> playCards,
            double totalScore, double targetScore, double minScore, double expectedScore, double maxScore)
        {
            double need = targetScore - totalScore;
            if (minScore >= need) return 1.0;
            if (maxScore < need) return 0.0;

            var probe = ScarletHandRecognizer.RecognizeHand(_config, playCards, state.Jokers);
            if (probe == null) return 0.0;

            bool hasLucky = probe.ScoringCards.Any(c => c.BuffType == PokerBuffType.LuckyCard);
            if (hasLucky)
            {
                double span = maxScore - minScore;
                if (span <= 1e-9) return expectedScore >= need ? 1.0 : 0.0;
                return Math.Clamp((expectedScore - need) / span, 0.0, 1.0);
            }

            var spaceScenarios = BuildSpaceScenarios(state);
            var magicScenarios = BuildMagicScenarios(state, probe);
            if (spaceScenarios.Count == 1 && magicScenarios.Count == 1)
                return expectedScore >= need ? 1.0 : 0.0;

            double p = 0, totalW = 0;
            foreach (var sp in spaceScenarios)
            {
                foreach (var mg in magicScenarios)
                {
                    var sim = state.Clone();
                    var simCards = MapPlayCards(state, sim, playCards);
                    var r = EvaluateSingle(sim, simCards, ScarletRandomMode.Expected, sp.Upgrade, mg.Buffs);
                    double w = sp.Weight * mg.Weight;
                    totalW += w;
                    if (r.Valid && totalScore + r.FinalScore >= targetScore) p += w;
                }
            }
            return totalW > 0 ? Math.Clamp(p / totalW, 0.0, 1.0) : 0.0;
        }

        private struct SpaceScenario
        {
            public bool Upgrade;
            public double Weight;
        }

        private static List<SpaceScenario> BuildSpaceScenarios(ScarletGameState state)
        {
            var space = state.Jokers.FirstOrDefault(j => j.JokerType == 41);
            if (space == null) return new List<SpaceScenario> { new() { Upgrade = false, Weight = 1 } };

            double chance = Math.Clamp(space.P(1, 2500), 0, 10000);
            double p = chance / 10000.0;
            var list = new List<SpaceScenario>();
            if (p < 1) list.Add(new SpaceScenario { Upgrade = false, Weight = 1 - p });
            if (p > 0) list.Add(new SpaceScenario { Upgrade = true, Weight = p });
            return list.Count > 0 ? list : new List<SpaceScenario> { new() { Upgrade = false, Weight = 1 } };
        }

        private struct MagicScenario
        {
            public IReadOnlyList<PokerBuffType>? Buffs;
            public double Weight;
            public bool Approximate;
        }

        private List<MagicScenario> BuildMagicScenarios(ScarletGameState state, HandRecognitionResult probe)
        {
            var magic = state.Jokers.FirstOrDefault(j => j.JokerType == 69);
            if (magic == null) return new List<MagicScenario> { new() { Buffs = null, Weight = 1 } };

            int main = probe.AllHandTypes.Count > 0 ? (int)probe.AllHandTypes[0] : 0;
            if (main != magic.TargetHandType)
                return new List<MagicScenario> { new() { Buffs = null, Weight = 1 } };

            int eligible = 0;
            foreach (var card in probe.ScoringCards)
                if (!card.BuffType.HasValue || (int)card.BuffType.Value <= 0) eligible++;

            var buffs = magic.BuffTypes;
            if (eligible <= 0 || buffs.Length == 0)
                return new List<MagicScenario> { new() { Buffs = null, Weight = 1 } };

            var result = new List<MagicScenario>();
            double combinations = Math.Pow(buffs.Length, eligible);
            if (combinations <= MaxMagicCombinations)
            {
                var current = new PokerBuffType[eligible];
                void Recurse(int idx)
                {
                    if (idx == eligible)
                    {
                        result.Add(new MagicScenario
                        {
                            Buffs = current.Select(b => (PokerBuffType)b).ToArray(),
                            Weight = 1.0 / combinations,
                        });
                        return;
                    }
                    foreach (int b in buffs)
                    {
                        current[idx] = (PokerBuffType)b;
                        Recurse(idx + 1);
                    }
                }
                Recurse(0);
            }
            else
            {
                // 组合数超过上限：按"所有合格牌统一吃同一种强化"做 8 个均匀场景，属于近似期望
                foreach (int b in buffs)
                {
                    result.Add(new MagicScenario
                    {
                        Buffs = Enumerable.Repeat((PokerBuffType)b, eligible).ToArray(),
                        Weight = 1.0 / buffs.Length,
                        Approximate = true,
                    });
                }
            }
            return result;
        }

        private static List<ScarletCard> MapPlayCards(ScarletGameState original, ScarletGameState sim,
            IReadOnlyList<ScarletCard> playCards)
        {
            // 优先按原 state 中的引用下标映射到克隆状态（保证同牌面不同 CardId 不会错配）
            var result = new List<ScarletCard>(playCards.Count);
            foreach (var pc in playCards)
            {
                int idx = -1;
                for (int i = 0; i < original.HandCards.Count; i++)
                {
                    if (ReferenceEquals(original.HandCards[i], pc)) { idx = i; break; }
                }
                if (idx < 0)
                {
                    for (int i = 0; i < original.HandCards.Count; i++)
                        if (original.HandCards[i].Id == pc.Id) { idx = i; break; }
                }
                if (idx < 0 || idx >= sim.HandCards.Count)
                    throw new InvalidOperationException($"出牌 {pc.Id} 不在当前手牌中，无法映射到模拟状态");
                result.Add(sim.HandCards[idx]);
            }
            return result;
        }

        /// <summary>单场景确定性执行（随机效果仍按 mode 折算，但分支选项固定）。</summary>
        private ScoreResult EvaluateSingle(ScarletGameState state, IReadOnlyList<ScarletCard> playCards,
            ScarletRandomMode mode, bool spaceUpgrade, IReadOnlyList<PokerBuffType>? forcedMagicBuffs)
        {
            var steps = new List<ScoreStep>();
            var phase = ScorePhase.Recognize;

            var rec = ScarletHandRecognizer.RecognizeHand(_config, playCards, state.Jokers);
            if (rec == null) return ScoreResult.Invalid("未识别到有效牌型");

            var handConfig = _config.GetHandConfig(rec.HandType);
            if (handConfig == null) return ScoreResult.Invalid($"缺少牌型配置 {rec.HandType}");

            var ctx = new ScoringContext
            {
                Config = _config,
                State = state,
                Cards = rec.ScoringCards,
                PlayCards = playCards,
                AllHandTypes = rec.AllHandTypes,
                HandType = rec.HandType,
                RandomMode = mode,
                ForcedMagicBuffs = forcedMagicBuffs,
            };

            // ── Setup ──
            phase = ScorePhase.Setup;
            for (int ji = 0; ji < state.Jokers.Count; ji++)
            {
                var joker = state.Jokers[ji];
                ctx.JokerIndex = ji;
                if (joker.HasSetupHook)
                    joker.RunSetup(ctx, spaceUpgrade);
            }

            // ── BaseScore ──
            phase = ScorePhase.BaseScore;
            int handLevel = state.GetHandLevel(rec.HandType);
            var (baseChips, baseMult) = handConfig.GetBase(handLevel);
            steps.Add(new ScoreStep
            {
                Phase = phase,
                Type = ScoreStepType.HandRecognized,
                HandType = rec.HandType,
                ChipsDelta = baseChips,
                MultDelta = baseMult,
                Label = $"{ScarletCardText.GetHandTypeName(rec.HandType)} Lv{handLevel} 初始 chips=+{baseChips} mult=+{baseMult}",
            });

            // ── CardModify ──
            phase = ScorePhase.CardModify;
            for (int ji = 0; ji < state.Jokers.Count; ji++)
            {
                var joker = state.Jokers[ji];
                ctx.JokerIndex = ji;
                joker.RunBeforeScore(ctx, playCards);
            }

            // ── PerCard ──
            phase = ScorePhase.PerCard;
            double totalCardChips = 0;
            double totalMult = baseMult;
            var cards = rec.ScoringCards;

            for (int ci = 0; ci < cards.Count; ci++)
            {
                int origIdx = rec.ScoringCardOrigIndices[ci];
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.CardPopUp,
                    CardIndex = origIdx,
                    CardId = cards[ci].Id,
                    Label = $"{cards[ci].GetFullName()} CardPopUp",
                });
            }

            for (int ci = 0; ci < cards.Count; ci++)
            {
                var card = cards[ci];
                int origIdx = rec.ScoringCardOrigIndices[ci];
                bool isStone = card.IsStoneCard();

                int retriggerCount = 0;
                if (!card.IsBroken && !isStone)
                {
                    foreach (var joker in state.Jokers)
                        retriggerCount += joker.GetCardRetriggerCount(card, state.Jokers);
                }
                int totalTriggers = 1 + retriggerCount;

                for (int trigger = 1; trigger <= totalTriggers; trigger++)
                {
                    if (card.IsBroken) break;

                    if (trigger > 1)
                    {
                        steps.Add(new ScoreStep
                        {
                            Phase = phase,
                            Type = ScoreStepType.CardRetrigger,
                            CardIndex = origIdx,
                            CardId = card.Id,
                            Label = $"{card.GetFullName()} 重触发 ({trigger}/{totalTriggers})",
                        });
                    }

                    ctx.CardIndex = origIdx;
                    ctx.Card = card;

                    // ① 牌面筹码
                    double cardChips = card.GetChipContribution(_config);
                    var chipType = card.BuffType == PokerBuffType.BonusCard ? ScoreStepType.CardBonusBuff
                        : card.BuffType == PokerBuffType.StoneCard ? ScoreStepType.CardStoneBuff
                        : ScoreStepType.CardChips;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = chipType,
                        CardIndex = origIdx,
                        CardId = card.Id,
                        ChipsDelta = cardChips,
                        Label = $"{card.GetFullName()} +{cardChips} chips",
                    });

                    // ② 牌面倍率（玻璃/倍率/幸运）
                    ctx.TotalMult = totalMult;
                    var mc = card.GetMultContribution(_config, totalMult, mode);
                    if (mc.MoneyBonus > 0) state.CurrentMoney += mc.MoneyBonus;

                    switch (mc.ContribType)
                    {
                        case CardMultContribType.MultCard:
                            steps.Add(new ScoreStep
                            {
                                Phase = phase,
                                Type = ScoreStepType.CardMultBuff,
                                CardIndex = origIdx,
                                CardId = card.Id,
                                MultDelta = mc.MultDelta,
                                Label = $"{card.GetFullName()} mult +{mc.MultDelta}",
                            });
                            break;

                        case CardMultContribType.GlassCard:
                            steps.Add(new ScoreStep
                            {
                                Phase = phase,
                                Type = ScoreStepType.CardGlassMult,
                                CardIndex = origIdx,
                                CardId = card.Id,
                                MultFactor = mc.MultFactor,
                                Label = $"{card.GetFullName()} mult ×{mc.MultFactor}",
                            });
                            break;

                        case CardMultContribType.LuckyCard:
                            if (mode == ScarletRandomMode.Expected)
                            {
                                // 期望口径：直接累加期望触发次数（不重复按整次触发计数）
                                ctx.LuckyTriggerCount += mc.LuckyExpectedTriggers;
                            }
                            if (mc.MultDelta > 0)
                            {
                                if (mode != ScarletRandomMode.Expected) ctx.LuckyTriggerCount += 1;
                                steps.Add(new ScoreStep
                                {
                                    Phase = phase,
                                    Type = ScoreStepType.CardLuckyMult,
                                    CardIndex = origIdx,
                                    CardId = card.Id,
                                    MultDelta = mc.MultDelta,
                                    Label = $"{card.GetFullName()} 幸运 +{mc.MultDelta:0.###} mult",
                                });
                            }
                            if (mc.MoneyBonus > 0)
                            {
                                if (mode != ScarletRandomMode.Expected) ctx.LuckyTriggerCount += 1;
                                steps.Add(new ScoreStep
                                {
                                    Phase = phase,
                                    Type = ScoreStepType.CardLuckyMoney,
                                    CardIndex = origIdx,
                                    CardId = card.Id,
                                    MoneyBonus = mc.MoneyBonus,
                                    Label = $"{card.GetFullName()} 幸运 +${mc.MoneyBonus:0.###}",
                                });
                            }
                            break;
                    }
                    if (mc.ContribType != CardMultContribType.None) totalMult = mc.NewMult;

                    ctx.CurrentChips = cardChips;
                    ctx.TotalMult = totalMult;

                    // ③ 卡牌版本（镀层）
                    ApplyCardEdition(card, ref cardChips, ref totalMult, origIdx, steps, phase);

                    // ④ 逐张小丑钩子（石块牌跳过，与 Lua 一致）
                    if (!isStone)
                    {
                        for (int ji = 0; ji < state.Jokers.Count; ji++)
                        {
                            var joker = state.Jokers[ji];
                            ctx.Card = card;
                            ctx.CardIndex = origIdx;
                            ctx.JokerIndex = ji;
                            ctx.CurrentChips = cardChips;

                            double newChips = joker.OnCardChips(ctx);
                            if (Math.Abs(newChips - cardChips) > 1e-9)
                            {
                                steps.Add(new ScoreStep
                                {
                                    Phase = phase,
                                    Type = ScoreStepType.JokerCardChips,
                                    JokerIndex = ji,
                                    CardIndex = origIdx,
                                    CardId = card.Id,
                                    ChipsDelta = newChips - cardChips,
                                    Label = $"小丑[{ji}]{joker.ConfigTypeName} → {card.GetFullName()} +{newChips - cardChips} chips",
                                });
                                cardChips = newChips;
                            }

                            double cardMultBonus = joker.OnCardMult(ctx);
                            if (Math.Abs(cardMultBonus) > 1e-12)
                            {
                                totalMult += cardMultBonus;
                                steps.Add(new ScoreStep
                                {
                                    Phase = phase,
                                    Type = ScoreStepType.JokerCardMult,
                                    JokerIndex = ji,
                                    CardIndex = origIdx,
                                    CardId = card.Id,
                                    MultDelta = cardMultBonus,
                                    Label = $"小丑[{ji}]{joker.ConfigTypeName} → {card.GetFullName()} +{cardMultBonus} mult",
                                });
                            }

                            double cardMultMul = joker.OnCardMultMul(ctx);
                            if (Math.Abs(cardMultMul - 1.0) > 1e-12)
                            {
                                totalMult *= cardMultMul;
                                steps.Add(new ScoreStep
                                {
                                    Phase = phase,
                                    Type = ScoreStepType.JokerCardMultMul,
                                    JokerIndex = ji,
                                    CardIndex = origIdx,
                                    CardId = card.Id,
                                    MultFactor = cardMultMul,
                                    Label = $"小丑[{ji}]{joker.ConfigTypeName} → {card.GetFullName()} ×{cardMultMul} mult",
                                });
                            }
                        }
                    }

                    totalCardChips += cardChips;
                }
            }

            double totalChips = baseChips + totalCardChips;

            // ── PerHeld：未打出的手牌（钢铁牌 ×倍率）──
            phase = ScorePhase.PerHeld;
            var playedSet = new HashSet<ScarletCard>(playCards, ReferenceEqualityComparer.Instance);
            var heldCards = new List<ScarletCard>();
            foreach (var card in state.HandCards)
                if (!playedSet.Contains(card)) heldCards.Add(card);

            int heldIdx = 0;
            foreach (var card in heldCards)
            {
                heldIdx++;
                if (card.BuffType != PokerBuffType.SteelCard) continue;
                double factor = 1.5;
                var bp = _config.GetBuffParam(PokerBuffType.SteelCard);
                if (bp != null && bp.Length > 0 && !double.IsNaN(bp[0])) factor = bp[0];
                totalMult *= factor;
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.HeldCardEffect,
                    CardId = card.Id,
                    CardIndex = heldIdx,
                    MultFactor = factor,
                    Label = $"手牌 {card.GetFullName()} (钢制) ×{factor} mult",
                });
            }
            // 现有知情者均未实现 OnHeldCardEffect，按 Lua 基类默认无操作处理

            // ── PerJoker ──
            phase = ScorePhase.PerJoker;
            for (int ji = 0; ji < state.Jokers.Count; ji++)
            {
                var joker = state.Jokers[ji];
                ctx.JokerIndex = ji;

                double bonus = joker.OnJokerChips(ctx);
                if (Math.Abs(bonus) > 1e-9)
                {
                    totalChips += bonus;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerChips,
                        JokerIndex = ji,
                        ChipsDelta = bonus,
                        Label = $"小丑[{ji}]{joker.ConfigTypeName} +{bonus:0.###} chips",
                    });
                }

                double multBonus = joker.OnJokerMult(ctx);
                if (Math.Abs(multBonus) > 1e-12)
                {
                    totalMult += multBonus;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerMult,
                        JokerIndex = ji,
                        MultDelta = multBonus,
                        Label = $"小丑[{ji}]{joker.ConfigTypeName} +{multBonus:0.###} mult",
                    });
                }

                double factor = joker.OnJokerMultMul(ctx);
                if (Math.Abs(factor - 1.0) > 1e-12)
                {
                    totalMult *= factor;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerMultMul,
                        JokerIndex = ji,
                        MultFactor = factor,
                        Label = $"小丑[{ji}]{joker.ConfigTypeName} ×{factor:0.###} mult",
                    });
                }

                ctx.TotalChips = totalChips;
                ctx.TotalMult = totalMult;
                ApplyJokerEdition(joker, ji, ref totalChips, ref totalMult, steps, phase);
            }

            // ── AfterScore ──
            phase = ScorePhase.AfterScore;
            for (int ji = 0; ji < state.Jokers.Count; ji++)
            {
                ctx.JokerIndex = ji;
                ctx.Score = totalChips;
                // 现有知情者均未重写 OnAfterScore
            }

            double rawScore = totalChips * totalMult;
            // 与 lc_B_GameManager:PlayCards 一致：最终得分向下取整后再计入 TotalScore
            double finalScore = Math.Floor(rawScore);
            steps.Add(new ScoreStep
            {
                Phase = phase,
                Type = ScoreStepType.FinalScore,
                FinalChips = totalChips,
                FinalMult = totalMult,
                FinalScore = finalScore,
                Label = $"最终得分 {totalChips:0.###} × {totalMult:0.###} = {rawScore:0.###} → floor {finalScore}",
            });

            return new ScoreResult
            {
                Valid = true,
                HandType = rec.HandType,
                Recognition = rec,
                BaseChips = baseChips,
                BaseMult = baseMult,
                TotalChips = totalChips,
                TotalMult = totalMult,
                RawScore = rawScore,
                FinalScore = finalScore,
                Steps = steps,
                ScoringCardIds = rec.ScoringCards.Select(c => c.Id).ToList(),
                PlayedCardIds = playCards.Select(c => c.Id).ToList(),
            };
        }

        private void ApplyCardEdition(ScarletCard card, ref double cardChips, ref double totalMult,
            int origIdx, List<ScoreStep> steps, ScorePhase phase)
        {
            int edition = card.Edition;
            if (edition == (int)JokerEdition.Foil)
            {
                double bonus = _config.GameConstants.FoilChips;
                cardChips += bonus;
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.CardEditionChips,
                    CardIndex = origIdx,
                    CardId = card.Id,
                    ChipsDelta = bonus,
                    Label = $"手牌[{origIdx}]{card.GetFullName()} Edition Foil +{bonus} chips",
                });
            }
            else if (edition == (int)JokerEdition.Holographic)
            {
                double bonus = _config.GameConstants.HolographicMult;
                totalMult += bonus;
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.CardEditionMult,
                    CardIndex = origIdx,
                    CardId = card.Id,
                    MultDelta = bonus,
                    Label = $"手牌[{origIdx}]{card.GetFullName()} Edition Holo +{bonus} mult",
                });
            }
            else if (edition == (int)JokerEdition.Polychrome)
            {
                double factor = _config.GameConstants.PolychromeMult;
                totalMult *= factor;
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.CardEditionMultMul,
                    CardIndex = origIdx,
                    CardId = card.Id,
                    MultFactor = factor,
                    Label = $"手牌[{origIdx}]{card.GetFullName()} Edition Polychrome ×{factor} mult",
                });
            }

            if (card.IsBroken)
            {
                steps.Add(new ScoreStep
                {
                    Phase = phase,
                    Type = ScoreStepType.CardGlassShatter,
                    CardIndex = origIdx,
                    CardId = card.Id,
                    Label = $"{card.GetFullName()} [破碎]",
                });
            }
        }

        private void ApplyJokerEdition(ScarletJoker joker, int jokerIndex, ref double totalChips,
            ref double totalMult, List<ScoreStep> steps, ScorePhase phase)
        {
            switch (joker.Edition)
            {
                case JokerEdition.Foil:
                {
                    double bonus = _config.GameConstants.FoilChips;
                    totalChips += bonus;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerEditionChips,
                        JokerIndex = jokerIndex,
                        ChipsDelta = bonus,
                        Label = $"小丑[{jokerIndex}]{joker.ConfigTypeName} Edition Foil +{bonus} chips",
                    });
                    break;
                }
                case JokerEdition.Holographic:
                {
                    double bonus = _config.GameConstants.HolographicMult;
                    totalMult += bonus;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerEditionMult,
                        JokerIndex = jokerIndex,
                        MultDelta = bonus,
                        Label = $"小丑[{jokerIndex}]{joker.ConfigTypeName} Edition Holo +{bonus} mult",
                    });
                    break;
                }
                case JokerEdition.Polychrome:
                {
                    double factor = _config.GameConstants.PolychromeMult;
                    totalMult *= factor;
                    steps.Add(new ScoreStep
                    {
                        Phase = phase,
                        Type = ScoreStepType.JokerEditionMultMul,
                        JokerIndex = jokerIndex,
                        MultFactor = factor,
                        Label = $"小丑[{jokerIndex}]{joker.ConfigTypeName} Edition Polychrome ×{factor} mult",
                    });
                    break;
                }
            }
        }
    }

    /// <summary>按引用比较卡牌（用于判断哪些手牌属于本次打出）。</summary>
    internal sealed class ReferenceEqualityComparer : IEqualityComparer<ScarletCard>
    {
        public static readonly ReferenceEqualityComparer Instance = new();

        public bool Equals(ScarletCard? x, ScarletCard? y) => ReferenceEquals(x, y);
        public int GetHashCode(ScarletCard obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}