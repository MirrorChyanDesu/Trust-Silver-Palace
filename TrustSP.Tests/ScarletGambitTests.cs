using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Infrastructure.ScarletGambit;
using TrustSP.Models.ScarletGambit;
using TrustSP.Services.Activities.ScarletGambit;
using TrustSP.ViewModels.Pages.VersionActivity.ScarletGambit;
using Xunit;

namespace TrustSP.Tests
{
    /// <summary>
    /// 红藤秘弈 M1~M3 验收测试：配置/牌型识别/确定性计分/策略穷举与必选过线/模拟闭环/异常暂停。
    /// </summary>
    public class ScarletGambitTests
    {
        // ─────────────────────────── 基础工具 ───────────────────────────

        private static string ResolveConfigDir()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Assets", "ScarletGambit", "Config");
            if (Directory.Exists(dir)) return dir;

            // 测试宿主目录回退到仓库 Assets
            string repoDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Assets", "ScarletGambit", "Config"));
            if (Directory.Exists(repoDir)) return repoDir;

            throw new DirectoryNotFoundException($"找不到红藤秘弈配置目录：{dir}");
        }

        private static ScarletGambitConfig LoadConfig()
            => ScarletGambitConfigLoader.LoadFromDirectory(ResolveConfigDir());

        private static ScarletCard Card(CardSuit suit, int number, string? id = null, PokerBuffType? buff = null)
        {
            var c = new ScarletCard
            {
                Id = id ?? $"{suit}-{number}-{Guid.NewGuid():N}",
                Suit = suit,
                Number = number,
                BuffType = buff,
            };
            if (buff == PokerBuffType.StoneCard) c.BuffValue = 50;
            return c;
        }

        private static ScarletJoker MakeJoker(ScarletGambitConfig config, int type)
        {
            var row = config.JokerRows.First(r => r.Type == type);
            return ScarletJoker.Create(row, config);
        }

        private static ScoreResult Score(ScarletGambitConfig config, ScarletGameState state,
            IReadOnlyList<ScarletCard> playCards, ScarletRandomMode mode = ScarletRandomMode.WorstCase,
            IEnumerable<ScarletJoker>? jokers = null)
        {
            state.Jokers = jokers?.Select(j => j.Clone()).ToList() ?? state.Jokers;
            if (state.HandCards.Count == 0)
                state.HandCards = playCards.ToList();
            return new ScarletScoreCalculator(config).Calculate(state, playCards, mode);
        }

        private sealed class TestConfigRepo : IScarletConfigRepository
        {
            private readonly ScarletGambitConfig _config;
            public TestConfigRepo(ScarletGambitConfig config) { _config = config; }
            public ScarletGambitConfig Current => _config;
            public void Reload() { }
        }

        private sealed class TamperingStateReader : IGameStateReader
        {
            private readonly IGameStateReader _inner;
            private readonly double _extra;
            public TamperingStateReader(IGameStateReader inner, double extra) { _inner = inner; _extra = extra; }

            public async Task<GameUiState> ReadAsync(CancellationToken ct)
            {
                var ui = await _inner.ReadAsync(ct);
                if (ui.TotalScore <= 0) return ui;
                return new GameUiState
                {
                    FieldId = ui.FieldId,
                    RoundIndex = ui.RoundIndex,
                    TargetScore = ui.TargetScore,
                    TotalScore = ui.TotalScore + _extra,
                    HandsRemaining = ui.HandsRemaining,
                    DiscardsRemaining = ui.DiscardsRemaining,
                    IsPlayable = ui.IsPlayable,
                    IsRoundWon = ui.IsRoundWon,
                    IsRunEnded = ui.IsRunEnded,
                    StateConfidence = ui.StateConfidence,
                    TargetScoreConfidence = ui.TargetScoreConfidence,
                    TotalScoreConfidence = ui.TotalScoreConfidence,
                    HandsRemainingConfidence = ui.HandsRemainingConfidence,
                    RawText = ui.RawText,
                    Jokers = ui.Jokers,
                    HandLevels = ui.HandLevels,
                };
            }
        }

        private sealed class SimHarness
        {
            public ScarletGambitConfig Config = null!;
            public ScarletStrategyOptions StrategyOptions = null!;
            public ScarletCoordinatorOptions CoordinatorOptions = null!;
            public SimulatedScarletWorld World = null!;
            public SimulatedHandCardRecognizer Recognizer = null!;
            public SimulatedGameStateReader StateReader = null!;
            public SimulatedPlayCardExecutor Executor = null!;
            public ImmediateStabilityWaiter Waiter = null!;
            public RoundCoordinator Coordinator = null!;

            public static SimHarness Create(Action<SimulatedScarletWorld>? setupWorld = null,
                Action<ScarletStrategyOptions>? setupStrategy = null,
                Action<ScarletCoordinatorOptions>? setupCoordinator = null,
                Func<IGameStateReader, IGameStateReader>? wrapReader = null)
            {
                var config = LoadConfig();
                var h = new SimHarness
                {
                    Config = config,
                    StrategyOptions = new ScarletStrategyOptions(),
                    CoordinatorOptions = new ScarletCoordinatorOptions(),
                };
                setupStrategy?.Invoke(h.StrategyOptions);
                setupCoordinator?.Invoke(h.CoordinatorOptions);

                h.World = new SimulatedScarletWorld(config, h.StrategyOptions);
                setupWorld?.Invoke(h.World);
                h.World.EnsureInitialized();

                h.Recognizer = new SimulatedHandCardRecognizer(h.World);
                h.StateReader = new SimulatedGameStateReader(h.World);
                h.Executor = new SimulatedPlayCardExecutor(h.World);
                h.Waiter = new ImmediateStabilityWaiter();

                var facade = new PlayStrategyFacade(new ScarletScoreCalculator(config), h.StrategyOptions);
                IGameStateReader reader = wrapReader != null ? wrapReader(h.StateReader) : h.StateReader;
                h.Coordinator = new RoundCoordinator(new TestConfigRepo(config), facade, h.Recognizer,
                    h.Executor, reader, h.Waiter, h.CoordinatorOptions);
                return h;
            }
        }

        // ─────────────────────────── M1：配置基线 ───────────────────────────

        [Fact]
        public void Config_Loads16Tables_AndAllJokerTypesImplemented()
        {
            var config = LoadConfig();

            Assert.False(string.IsNullOrWhiteSpace(config.ConfigFingerprint));
            Assert.False(string.IsNullOrWhiteSpace(ScarletGambitConfig.RuleVersion));
            Assert.True(config.GameConstants.HandLimit > 0);
            Assert.True(config.GameConstants.MaxJokerSlots > 0);

            // 牌型表：实装 Pair..StraightFlush 共 9 种
            Assert.NotNull(config.GetHandConfig(HandType.Pair));
            Assert.NotNull(config.GetHandConfig(HandType.TwoPair));
            Assert.NotNull(config.GetHandConfig(HandType.ThreeOfAKind));
            Assert.NotNull(config.GetHandConfig(HandType.Straight));
            Assert.NotNull(config.GetHandConfig(HandType.Flush));
            Assert.NotNull(config.GetHandConfig(HandType.FullHouse));
            Assert.NotNull(config.GetHandConfig(HandType.FourOfAKind));
            Assert.NotNull(config.GetHandConfig(HandType.StraightFlush));

            // 强化表关键参数
            Assert.Equal(30, config.GameConstants.BonusCardChips);
            Assert.NotNull(config.GetBuffParam(PokerBuffType.LuckyCard));
            Assert.Equal(4, config.GetBuffParam(PokerBuffType.LuckyCard)!.Length);

            // 知情者表每一行都必须在 C# 中有实现，不允许静默漏掉配置里存在的 Joker
            Assert.NotEmpty(config.JokerRows);
            var missing = config.JokerRows.Select(r => r.Type).Distinct().Where(t => !ScarletJoker.IsImplementedType(t)).ToList();
            Assert.True(missing.Count == 0, "存在未实现的 Joker Type: " + string.Join(",", missing));

            // Pve 关卡表可用于目标分查表
            Assert.NotEmpty(config.PveFields);
        }

        // ─────────────────────────── M1：牌型识别 ───────────────────────────

        [Fact]
        public void HandRecognizer_BasicHandTypes_MatchLuaRules()
        {
            var config = LoadConfig();

            // 对子 5,5 → 两张都计分
            var pairCards = new List<ScarletCard> { Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5) };
            var pair = ScarletHandRecognizer.RecognizeHand(config, pairCards, null);
            Assert.NotNull(pair);
            Assert.Equal(HandType.Pair, pair!.HandType);
            Assert.Equal(2, pair.ScoringCards.Count);

            // 三条 10
            var threeCards = new List<ScarletCard> { Card(CardSuit.Spades, 10), Card(CardSuit.Hearts, 10), Card(CardSuit.Diamonds, 10) };
            Assert.Equal(HandType.ThreeOfAKind, ScarletHandRecognizer.RecognizeHand(config, threeCards, null)!.HandType);

            // 同花顺 红桃 5-9
            var straightFlush = new List<ScarletCard>
            {
                Card(CardSuit.Hearts, 5), Card(CardSuit.Hearts, 6), Card(CardSuit.Hearts, 7),
                Card(CardSuit.Hearts, 8), Card(CardSuit.Hearts, 9),
            };
            var sf = ScarletHandRecognizer.RecognizeHand(config, straightFlush, null)!;
            Assert.Equal(HandType.StraightFlush, sf.HandType);
            Assert.Equal(5, sf.ScoringCards.Count);

            // 高牌 2,7,J → 只有 J 计分
            var highCards = new List<ScarletCard> { Card(CardSuit.Spades, 2), Card(CardSuit.Hearts, 7), Card(CardSuit.Diamonds, 11) };
            var hc = ScarletHandRecognizer.RecognizeHand(config, highCards, null)!;
            Assert.Equal(HandType.HighCard, hc.HandType);
            Assert.Single(hc.ScoringCards);
            Assert.Equal(11, hc.ScoringCards[0].Number);

            // A 可作高牌参与 10-J-Q-K-A 顺子
            var aceHigh = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 10), Card(CardSuit.Hearts, 11), Card(CardSuit.Diamonds, 12),
                Card(CardSuit.Clubs, 13), Card(CardSuit.Spades, 1),
            };
            Assert.Equal(HandType.Straight, ScarletHandRecognizer.RecognizeHand(config, aceHigh, null)!.HandType);
        }

        [Fact]
        public void HandRecognizer_JokerRules_Splash_Vision_FourFinger()
        {
            var config = LoadConfig();

            // Splash（Type 15）：所有打出的牌都计分
            var splash = MakeJoker(config, 15);
            var pairCards = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5),
                Card(CardSuit.Diamonds, 10), Card(CardSuit.Clubs, 12),
            };
            var r = ScarletHandRecognizer.RecognizeHand(config, pairCards, new[] { splash })!;
            Assert.Equal(HandType.Pair, r.HandType);
            Assert.Equal(4, r.ScoringCards.Count);

            // FourFinger（Type 18）：4 张同花即可判定同花
            var fourFinger = MakeJoker(config, 18);
            var fourFlush = new List<ScarletCard>
            {
                Card(CardSuit.Hearts, 2), Card(CardSuit.Hearts, 6), Card(CardSuit.Hearts, 9),
                Card(CardSuit.Hearts, 12), Card(CardSuit.Clubs, 4),
            };
            var ff = ScarletHandRecognizer.RecognizeHand(config, fourFlush, new[] { fourFinger })!;
            Assert.Equal(HandType.Flush, ff.HandType);
            Assert.Contains(ff.AllHandTypes, h => h == HandType.Flush);

            // Blurred（Type 20）：红黑分组判定同花（红桃与黑桃同组）
            var blurred = MakeJoker(config, 20);
            var blurCards = new List<ScarletCard>
            {
                Card(CardSuit.Hearts, 2), Card(CardSuit.Spades, 4), Card(CardSuit.Hearts, 7),
                Card(CardSuit.Spades, 9), Card(CardSuit.Hearts, 13),
            };
            Assert.Equal(HandType.Flush, ScarletHandRecognizer.RecognizeHand(config, blurCards, new[] { blurred })!.HandType);
        }

        // ─────────────────────────── M1：确定性计分 ───────────────────────────

        [Fact]
        public void ScoreCalculator_DeterministicCases_MatchFormulaExactly()
        {
            var config = LoadConfig();
            var calc = new ScarletScoreCalculator(config);

            // 基础对子 5,5
            var pairCards = new List<ScarletCard> { Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5) };
            var pairBase = config.GetHandConfig(HandType.Pair)!.GetBase(1);
            var rPair = Score(config, new ScarletGameState(), pairCards);
            Assert.True(rPair.Valid);
            Assert.Equal(HandType.Pair, rPair.HandType);
            Assert.Equal(Math.Floor((pairBase.Chips + 5 + 5) * pairBase.Mult), rPair.FinalScore);
            Assert.Equal(rPair.FinalScore, rPair.RawScore); // 确定性案例 raw 为整数，floor 后不变

            // 倍率牌：7♠(MultCard) + 7♥ → +4 倍率（配置表参数）
            var multDelta = config.GetBuffParam(PokerBuffType.MultCard)![0];
            var multCards = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 7, buff: PokerBuffType.MultCard),
                Card(CardSuit.Hearts, 7),
            };
            var rMult = Score(config, new ScarletGameState(), multCards);
            Assert.Equal(Math.Floor((pairBase.Chips + 7 + 7) * (pairBase.Mult + multDelta)), rMult.FinalScore);

            // 奖励牌：5♠(BonusCard) + 5♥ → 额外 +BonusCardChips
            var bonusCards = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 5, buff: PokerBuffType.BonusCard),
                Card(CardSuit.Hearts, 5),
            };
            var rBonus = Score(config, new ScarletGameState(), bonusCards);
            Assert.Equal(Math.Floor((pairBase.Chips + (5 + config.GameConstants.BonusCardChips) + 5) * pairBase.Mult), rBonus.FinalScore);

            // 玻璃牌（最不利口径：倍率 ×2 且不碎）
            var glassFactor = config.GetBuffParam(PokerBuffType.GlassCard)![0];
            var glassCards = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 8, buff: PokerBuffType.GlassCard),
                Card(CardSuit.Hearts, 8),
            };
            var rGlass = Score(config, new ScarletGameState(), glassCards);
            Assert.Equal(Math.Floor((pairBase.Chips + 8 + 8) * pairBase.Mult * glassFactor), rGlass.FinalScore);

            // 牌型等级 3 的对子
            var stateLv3 = new ScarletGameState();
            stateLv3.HandLevels[HandType.Pair] = 3;
            var pairBaseLv3 = config.GetHandConfig(HandType.Pair)!.GetBase(3);
            var rLv3 = Score(config, stateLv3, pairCards);
            Assert.Equal(Math.Floor((pairBaseLv3.Chips + 5 + 5) * pairBaseLv3.Mult), rLv3.FinalScore);

            // 同花顺
            var sfCards = new List<ScarletCard>
            {
                Card(CardSuit.Hearts, 5), Card(CardSuit.Hearts, 6), Card(CardSuit.Hearts, 7),
                Card(CardSuit.Hearts, 8), Card(CardSuit.Hearts, 9),
            };
            var sfBase = config.GetHandConfig(HandType.StraightFlush)!.GetBase(1);
            var rSf = Score(config, new ScarletGameState(), sfCards);
            Assert.Equal(Math.Floor((sfBase.Chips + 5 + 6 + 7 + 8 + 9) * sfBase.Mult), rSf.FinalScore);

            // 计分流水线阶段顺序：BaseScore → PerCard → AfterScore（无 Joker 时不会有 PerJoker 步骤）
            var phases = rPair.Steps.Select(s => s.Phase).ToList();
            Assert.Contains(ScorePhase.BaseScore, phases);
            Assert.Contains(ScorePhase.PerCard, phases);
            Assert.Contains(ScorePhase.AfterScore, phases);
            Assert.True(phases.IndexOf(ScorePhase.BaseScore) < phases.IndexOf(ScorePhase.PerCard));
            Assert.True(phases.IndexOf(ScorePhase.PerCard) < phases.IndexOf(ScorePhase.AfterScore));

            // 带知情者时 PerJoker 阶段生效：TheBanner（Type 24）按剩余弃牌次数加筹码
            var banner = MakeJoker(config, 24);
            var stateBanner = new ScarletGameState { DiscardsRemaining = 4, Jokers = new List<ScarletJoker> { banner } };
            var rBanner = Score(config, stateBanner, pairCards);
            var bannerChips = 4 * banner.P(1, 30);
            Assert.Equal(Math.Floor((pairBase.Chips + 5 + 5 + bannerChips) * pairBase.Mult), rBanner.FinalScore);
            var bannerPhases = rBanner.Steps.Select(s => s.Phase).ToList();
            Assert.Contains(ScorePhase.PerJoker, bannerPhases);
            Assert.True(bannerPhases.IndexOf(ScorePhase.PerCard) < bannerPhases.IndexOf(ScorePhase.PerJoker));
            Assert.True(bannerPhases.IndexOf(ScorePhase.PerJoker) < bannerPhases.IndexOf(ScorePhase.AfterScore));
        }

        [Fact]
        public void ScoreCalculator_SpaceJoker_ProducesExpectedAndBounds()
        {
            var config = LoadConfig();
            var space = MakeJoker(config, 41);
            var pairCards = new List<ScarletCard> { Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5) };

            var base1 = config.GetHandConfig(HandType.Pair)!.GetBase(1);
            var base2 = config.GetHandConfig(HandType.Pair)!.GetBase(2);
            double worst = Math.Floor((base1.Chips + 10) * base1.Mult);
            double best = Math.Floor((base2.Chips + 10) * base2.Mult);
            double expected = worst * 0.75 + best * 0.25;

            var calc = new ScarletScoreCalculator(config);
            ScarletGameState MakeSpaceState()
            {
                var s = new ScarletGameState();
                s.Jokers.Add(space.Clone());
                s.HandCards = pairCards.Select(c => c.Clone()).ToList();
                return s;
            }
            var sW = MakeSpaceState(); var rWorst = calc.Calculate(sW, sW.HandCards.ToList(), ScarletRandomMode.WorstCase);
            var sB = MakeSpaceState(); var rBest = calc.Calculate(sB, sB.HandCards.ToList(), ScarletRandomMode.BestCase);
            var sE = MakeSpaceState(); var rExp = calc.Calculate(sE, sE.HandCards.ToList(), ScarletRandomMode.Expected);

            Assert.Equal(worst, rWorst.FinalScore);
            Assert.Equal(best, rBest.FinalScore);
            Assert.InRange(rExp.FinalScore, worst, best);
            Assert.Equal(expected, rExp.FinalScore, 3);
        }

        // ─────────────────────────── M2：策略门面 ───────────────────────────

        private static PlayDecision Decide(ScarletGambitConfig config, ScarletGameState state,
            ScarletStrategyOptions? options = null, long version = 1, int handLimit = 8)
        {
            var ctx = PlayDecisionContext.Create(config, state, options ?? new ScarletStrategyOptions(),
                fieldId: 1, roundIndex: 1, stateVersion: version, effectiveHandLimit: handLimit);
            return new PlayStrategyFacade(new ScarletScoreCalculator(config), options).Decide(ctx);
        }

        [Fact]
        public void Strategy_EnumeratesAllLegalSubsets_WithConfigurableSelectionLimit()
        {
            var config = LoadConfig();
            var state = new ScarletGameState
            {
                TargetScore = 100000,
                HandsRemaining = 4,
                HandCards = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 2), Card(CardSuit.Hearts, 2), Card(CardSuit.Diamonds, 5),
                    Card(CardSuit.Clubs, 7), Card(CardSuit.Spades, 9), Card(CardSuit.Hearts, 11),
                    Card(CardSuit.Diamonds, 12), Card(CardSuit.Clubs, 13),
                },
            };

            // 默认上限 5：Σ C(8,k), k=1..5 = 8+28+56+70+56 = 218
            var d5 = Decide(config, state);
            Assert.Equal(218, d5.Trace!.TotalCandidateCount);
            Assert.Equal(10, d5.Trace.TopCandidates.Count);

            // 上限做成配置项：改成 3 → 8+28+56 = 92
            var d3 = Decide(config, state, new ScarletStrategyOptions { MaxCardsPerPlay = 3 });
            Assert.Equal(92, d3.Trace!.TotalCandidateCount);
        }

        [Fact]
        public void Strategy_FindsBruteForceMaximum_AndPicksFourOfAKind()
        {
            var config = LoadConfig();
            var cards = new List<ScarletCard>
            {
                Card(CardSuit.Spades, 5, "S1-1-5"), Card(CardSuit.Hearts, 5, "S1-2-5"),
                Card(CardSuit.Diamonds, 5, "S1-3-5"), Card(CardSuit.Clubs, 5, "S1-4-5"),
                Card(CardSuit.Spades, 13, "S1-1-13"), Card(CardSuit.Hearts, 13, "S1-2-13"),
                Card(CardSuit.Clubs, 2, "S1-4-2"), Card(CardSuit.Diamonds, 9, "S1-3-9"),
            };
            var state = new ScarletGameState
            {
                TargetScore = 100000,
                HandsRemaining = 4,
                HandCards = cards,
            };

            var decision = Decide(config, state);
            Assert.Equal(HandType.FourOfAKind, decision.HandType);
            Assert.Equal(new[] { "S1-1-5", "S1-2-5", "S1-3-5", "S1-4-5" }.OrderBy(x => x),
                decision.SelectedCardIds.OrderBy(x => x));
            Assert.Equal(4, decision.SelectedCardIds.Count); // 同分时操作更简单：不额外带踢脚牌
            Assert.False(decision.GuaranteedClear);
            Assert.Equal(ReachabilityStatus.InsufficientHands, decision.Reachability);

            // 穷举校验：手工计算全部子集的最高分，必须与策略一致
            var calc = new ScarletScoreCalculator(config);
            double bruteMax = 0;
            int n = cards.Count;
            for (int mask = 1; mask < (1 << n); mask++)
            {
                if (System.Numerics.BitOperations.PopCount((uint)mask) > 5) continue;
                var sim = state.Clone();
                var subset = new List<ScarletCard>();
                for (int i = 0; i < n; i++)
                    if ((mask & (1 << i)) != 0) subset.Add(sim.HandCards[i]);
                var r = calc.Calculate(sim, subset, ScarletRandomMode.WorstCase);
                if (r.Valid && r.FinalScore > bruteMax) bruteMax = r.FinalScore;
            }
            Assert.Equal(bruteMax, decision.ExpectedScore);
        }

        [Fact]
        public void Strategy_GuaranteedClear_BeatsHigherScoreNonClearing_GrowthCannotDelayClear()
        {
            var config = LoadConfig();
            var state = new ScarletGameState
            {
                TargetScore = 100,
                HandsRemaining = 4,
                HandCards = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 12), Card(CardSuit.Hearts, 12), Card(CardSuit.Diamonds, 4),
                    Card(CardSuit.Clubs, 6), Card(CardSuit.Spades, 8), Card(CardSuit.Hearts, 10),
                },
            };

            var decision = Decide(config, state);
            Assert.True(decision.GuaranteedClear);
            Assert.True(decision.MinScore + state.TotalScore >= state.TargetScore);
            Assert.Equal(ReachabilityStatus.GuaranteedClear, decision.Reachability);
            Assert.Equal(0, decision.NeedAfterPlay);

            // 存在确定过线组合时，选中的必须也是所有确定过线候选里期望分最高的
            var guaranteed = decision.Ranking.Where(c => c.GuaranteedClear).ToList();
            Assert.NotEmpty(guaranteed);
            Assert.True(decision.Ranking[0].GuaranteedClear);
            Assert.Equal(guaranteed.Max(c => c.ExpectedScore), decision.ExpectedScore, 6);
        }

        [Fact]
        public void Strategy_PossibleClear_UsesProbabilityBeforeExpected_AndReportsBranches()
        {
            var config = LoadConfig();
            var space = MakeJoker(config, 41);
            var state = new ScarletGameState
            {
                TargetScore = 150,
                TotalScore = 0,
                HandsRemaining = 4,
                Jokers = new List<ScarletJoker> { space },
                HandCards = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5), Card(CardSuit.Clubs, 2),
                    Card(CardSuit.Diamonds, 9), Card(CardSuit.Clubs, 13),
                },
            };

            var decision = Decide(config, state);
            Assert.False(decision.GuaranteedClear);
            Assert.True(decision.PossibleClear);
            Assert.Equal(ReachabilityStatus.PossibleClear, decision.Reachability);
            Assert.Equal(0.25, decision.ClearProbability, 3);
            Assert.Equal(HandType.Pair, decision.HandType);
            Assert.True(decision.HasRandomness);

            // 去掉 SpaceJoker：同样手牌无法过线 → 走"本手无法过线"分支，选期望最高
            state.Jokers.Clear();
            var decisionNoJoker = Decide(config, state);
            Assert.False(decisionNoJoker.GuaranteedClear);
            Assert.False(decisionNoJoker.PossibleClear);
            Assert.Equal(ReachabilityStatus.CannotClearNow, decisionNoJoker.Reachability);
            Assert.Equal(HandType.Pair, decisionNoJoker.HandType);
        }

        [Fact]
        public void Strategy_LastHandCannotClear_IsInsufficientHands()
        {
            var config = LoadConfig();
            var state = new ScarletGameState
            {
                TargetScore = 5000,
                TotalScore = 0,
                HandsRemaining = 1,
                HandCards = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 5), Card(CardSuit.Hearts, 5), Card(CardSuit.Clubs, 2),
                    Card(CardSuit.Diamonds, 9), Card(CardSuit.Clubs, 13),
                },
            };

            var decision = Decide(config, state);
            Assert.Equal(ReachabilityStatus.InsufficientHands, decision.Reachability);
            Assert.False(decision.ReachesTarget);
            Assert.True(decision.NeedAfterPlay > 0);
        }

        [Fact]
        public void Ledger_ReconcileField_RespectsPerFieldConfidence()
        {
            double lowConf = ScarletLedger.ReconcileField("累计分", 100, 130, 0.4, 0.8, out string? noteLow);
            Assert.Equal(100, lowConf);
            Assert.NotNull(noteLow);

            double highConf = ScarletLedger.ReconcileField("累计分", 100, 130, 0.95, 0.8, out string? noteHigh);
            Assert.Equal(130, highConf);
            Assert.NotNull(noteHigh);

            double same = ScarletLedger.ReconcileField("累计分", 100, 100, 0.95, 0.8, out string? noteSame);
            Assert.Equal(100, same);
            Assert.Null(noteSame);
        }

        // ─────────────────────────── M3：模拟闭环 ───────────────────────────

        [Fact]
        public async Task Coordinator_SimulatedLoop_AccumulatesMultiHands_StopsImmediatelyOnWin()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(world =>
            {
                var deck = SimulatedScarletWorld.BuildStandardDeck(1);
                // 牌库顶（下一手补牌）：三张 A + Q，保证第二手能凑出三条 A 过线
                var top = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 1, "top-A-S"), Card(CardSuit.Hearts, 1, "top-A-H"),
                    Card(CardSuit.Diamonds, 1, "top-A-D"), Card(CardSuit.Clubs, 12, "top-Q-C"),
                };
                top.AddRange(deck.Where(c => !top.Any(t => t.Suit == c.Suit && t.Number == c.Number)));
                var hand = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 13, "h-K-S"), Card(CardSuit.Hearts, 13, "h-K-H"),
                    Card(CardSuit.Spades, 5, "h-5-S"), Card(CardSuit.Diamonds, 5, "h-5-D"),
                    Card(CardSuit.Clubs, 3, "h-3-C"), Card(CardSuit.Diamonds, 4, "h-4-D"),
                    Card(CardSuit.Clubs, 9, "h-9-C"), Card(CardSuit.Diamonds, 2, "h-2-D"),
                };
                world.InitializeRound(1, 1, targetScore: 200, deckCards: top, initialHand: hand);
            });

            await h.Coordinator.RunAsync(CancellationToken.None);

            Assert.Equal(ScarletAutomationState.Completed, h.Coordinator.State);
            Assert.True(h.Coordinator.Ledger.RoundWon);
            Assert.True(h.World.IsRoundWon);
            Assert.True(h.Coordinator.Ledger.State.TotalScore >= 200);
            Assert.Equal(2, h.Coordinator.DecisionHistory.Count);

            foreach (var trace in h.Coordinator.DecisionHistory)
            {
                Assert.True(trace.ReconciledMatched == true);
                Assert.Equal(trace.PredictedScore!.Value, trace.ActualScore!.Value, 6);
                Assert.False(string.IsNullOrEmpty(trace.ActualPlayedCardIds));
                Assert.True(trace.TopCandidates.Count <= 10);
            }

            // 第一手：两对（K、5）= (40 + 10×2 + 5×2) × 2 = 140；第二手：补牌后三条 A 过线
            Assert.Equal(140, h.Coordinator.DecisionHistory[0].ActualScore!.Value, 3);
            Assert.True(h.Coordinator.DecisionHistory[1].ActualScore!.Value >= 60);

            // 过线后不再补牌：手牌只是打掉三条 A 后的剩余牌，未补至上限 8
            Assert.True(h.World.State.HandCards.Count < h.World.EffectiveHandLimit);
            Assert.Equal(5, h.World.State.HandCards.Count);

            // 日志应包含关键闭环节点
            var logs = string.Join("\n", h.Coordinator.DecisionHistory.Select(t => t.ToSummaryText()));
            Assert.Contains("对账=True", logs);
        }

        [Fact]
        public async Task Coordinator_DeterministicPredictionMismatch_PausesAndRescans()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(
                world =>
                {
                    var hand = new List<ScarletCard>
                    {
                        Card(CardSuit.Spades, 5, "m-5-S"), Card(CardSuit.Hearts, 5, "m-5-H"),
                        Card(CardSuit.Clubs, 2, "m-2-C"), Card(CardSuit.Diamonds, 9, "m-9-D"),
                        Card(CardSuit.Clubs, 13, "m-K-C"),
                    };
                    world.InitializeRound(1, 1, targetScore: 100, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
                },
                wrapReader: inner => new TamperingStateReader(inner, extra: 3));

            var decision = await h.Coordinator.RunSingleStepAsync(CancellationToken.None);

            Assert.Null(decision);
            Assert.Equal(ScarletAutomationState.Faulted, h.Coordinator.State);
            Assert.Single(h.Coordinator.DecisionHistory);
            var trace = h.Coordinator.DecisionHistory[0];
            Assert.False(trace.ReconciledMatched == true);
            Assert.Equal(trace.PredictedScore!.Value + 3, trace.ActualScore!.Value, 6);
            // 全量重扫：账本已按界面高置信读数同步，手牌已重新识别
            Assert.True(h.Coordinator.Ledger.State.TotalScore > 0);
            Assert.NotEmpty(h.Coordinator.Ledger.State.HandCards);
        }

        [Fact]
        public async Task Coordinator_LowConfidenceRecognition_RetriesThenSucceeds()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(world =>
            {
                var hand = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 6, "l-6-S"), Card(CardSuit.Hearts, 6, "l-6-H"),
                    Card(CardSuit.Clubs, 2, "l-2-C"), Card(CardSuit.Diamonds, 9, "l-9-D"),
                };
                world.InitializeRound(1, 1, targetScore: 100, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
            });
            h.Recognizer.LowConfidenceAttemptsRemaining = 1;

            var decision = await h.Coordinator.RunSingleStepAsync(CancellationToken.None);
            Assert.NotNull(decision);
            Assert.Single(h.Coordinator.DecisionHistory);
            Assert.True(h.World.State.TotalScore > 0);

            // 连续低置信度超过重截上限：不出牌，进入异常停止
            var h2 = SimHarness.Create(world =>
            {
                var hand = new List<ScarletCard> { Card(CardSuit.Spades, 6, "l2-6-S"), Card(CardSuit.Hearts, 6, "l2-6-H") };
                world.InitializeRound(1, 1, targetScore: 100, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
            });
            h2.Recognizer.LowConfidenceAttemptsRemaining = 10;
            var d2 = await h2.Coordinator.RunSingleStepAsync(CancellationToken.None);
            Assert.Null(d2);
            Assert.Equal(ScarletAutomationState.Faulted, h2.Coordinator.State);
            Assert.Empty(h2.Coordinator.DecisionHistory);
            Assert.Equal(0, h2.World.State.TotalScore); // 没有出牌
            Assert.Equal(4, h2.World.State.HandsRemaining);
        }

        [Fact]
        public async Task Coordinator_ClickNoChange_ReRecognizesWithoutBlindClick()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(world =>
            {
                var hand = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 7, "c-7-S"), Card(CardSuit.Hearts, 7, "c-7-H"),
                    Card(CardSuit.Clubs, 2, "c-2-C"), Card(CardSuit.Diamonds, 9, "c-9-D"),
                };
                world.InitializeRound(1, 1, targetScore: 80, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
                world.SimulateClickFailure = true; // 第一次点击模拟失败
            });

            var decision = await h.Coordinator.RunSingleStepAsync(CancellationToken.None);

            Assert.NotNull(decision);
            Assert.Equal(ScarletAutomationState.Completed, h.Coordinator.State); // 对子 7 一手过线
            Assert.Single(h.Coordinator.DecisionHistory);
            Assert.True(h.World.State.TotalScore > 0);
            Assert.Equal(3, h.World.State.HandsRemaining); // 只真正出牌一次，没有重复扣次数
        }

        [Fact]
        public async Task Coordinator_ExpiredStateVersion_DiscardsOldDecision()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(world =>
            {
                var hand = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 8, "e-8-S"), Card(CardSuit.Hearts, 8, "e-8-H"),
                    Card(CardSuit.Clubs, 2, "e-2-C"), Card(CardSuit.Diamonds, 9, "e-9-D"),
                };
                world.InitializeRound(1, 1, targetScore: 100, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
            });

            // 第一次决策发出后立即篡改账本版本（模拟外部状态变化），协调器必须放弃旧决策重新识别
            bool bumped = false;
            // 用事件在策略完成后立刻 bump 版本，模拟外部状态变化
            h.Coordinator.DecisionMade += _ =>
            {
                if (!bumped)
                {
                    bumped = true;
                    h.Coordinator.Ledger.BumpVersion();
                }
            };

            var decision = await h.Coordinator.RunSingleStepAsync(CancellationToken.None);
            Assert.NotNull(decision);
            Assert.True(bumped);
            Assert.Single(h.Coordinator.DecisionHistory);
            Assert.True(h.World.State.TotalScore > 0);
            Assert.Equal(3, h.World.State.HandsRemaining);
        }

        [Fact]
        public async Task AutomationViewModel_RunsSimulatedFlow_AndUpdatesDisplayState()
        {
            var config = LoadConfig();
            var h = SimHarness.Create(world =>
            {
                var hand = new List<ScarletCard>
                {
                    Card(CardSuit.Spades, 9, "v-9-S"), Card(CardSuit.Hearts, 9, "v-9-H"),
                    Card(CardSuit.Clubs, 2, "v-2-C"), Card(CardSuit.Diamonds, 4, "v-4-D"),
                };
                world.InitializeRound(1, 1, targetScore: 90, deckCards: SimulatedScarletWorld.BuildStandardDeck(1), initialHand: hand);
            });

            using var vm = new AutomationViewModel(h.Coordinator);
            await vm.StartCommand.ExecuteAsync(null);

            Assert.True(vm.Round.RoundWon);
            Assert.Equal("回合结束", vm.StatusText);
            Assert.NotEmpty(vm.Logs);
            Assert.Contains("对账", string.Join("\n", vm.Logs));
            Assert.False(vm.CanStart == false);
            Assert.Contains("对子", vm.LastDecisionText);
            Assert.Contains("对账=True", vm.LastTraceText);
        }
    }
}