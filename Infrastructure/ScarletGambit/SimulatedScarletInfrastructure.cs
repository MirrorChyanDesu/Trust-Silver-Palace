using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Models.ScarletGambit;

namespace TrustSP.Infrastructure.ScarletGambit
{
    /// <summary>单次模拟出牌的结果（含模拟世界内部结算后的分数）。</summary>
    public sealed class SimulatedPlayOutcome
    {
        public bool Executed { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
        public double ActualScore { get; init; }
        public ScoreResult? ScoreResult { get; init; }
        public bool RoundWon { get; init; }
        public bool RunEnded { get; init; }
    }

    /// <summary>
    /// 模拟对局世界（仅用于 M3 闭环验收与离线演示）：
    /// 持有权威 ScarletGameState，按真实规则扣牌、加分、过线即胜、未胜补牌。
    /// 真实识别/点击接入前，由它充当"游戏本体"，让模拟识别器/状态读取器/执行器共享同一状态。
    /// 注意：这是基础设施测试替身，不属于 Model，也不参与策略决策。
    /// </summary>
    public sealed class SimulatedScarletWorld
    {
        private readonly ScarletScoreCalculator _calculator;
        private bool _initialized;

        public ScarletGambitConfig Config { get; }
        public ScarletStrategyOptions Options { get; }
        /// <summary>模拟实机随机效果时采用的固定口径（默认最不利结果，保证得到具体可复现的整数得分）。</summary>
        public ScarletRandomMode ActualRandomMode { get; set; } = ScarletRandomMode.WorstCase;

        public ScarletGameState State { get; private set; } = new();
        public int FieldId { get; private set; }
        public int RoundIndex { get; private set; }
        public bool IsRoundWon { get; private set; }
        public bool IsRunEnded { get; private set; }
        /// <summary>测试开关：模拟"点击后界面无变化"。</summary>
        public bool SimulateClickFailure { get; set; }

        public SimulatedScarletWorld(ScarletGambitConfig config, ScarletStrategyOptions? options = null)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            Options = options ?? new ScarletStrategyOptions();
            _calculator = new ScarletScoreCalculator(Config);
        }

        public ScarletScoreCalculator Calculator => _calculator;

        public bool IsPlayable => _initialized && !IsRoundWon && !IsRunEnded && State.HandsRemaining > 0 && State.HandCards.Count > 0;

        public int EffectiveHandLimit
        {
            get
            {
                int limit = Config.GameConstants.HandLimit;
                foreach (var j in State.Jokers) limit += j.GetHandLimitModifier();
                return Math.Max(1, limit);
            }
        }

        public void EnsureInitialized()
        {
            if (_initialized) return;

            // 默认演示回合一：2 副标准牌，起手故意留一组对子，便于在界面直接看到自动出牌效果
            var deck = BuildStandardDeck(2);
            var demoHandSpecs = new (CardSuit Suit, int Number)[]
            {
                (CardSuit.Hearts, 4), (CardSuit.Spades, 4), (CardSuit.Hearts, 7), (CardSuit.Clubs, 9),
                (CardSuit.Diamonds, 2), (CardSuit.Spades, 11), (CardSuit.Clubs, 13), (CardSuit.Diamonds, 6),
            };
            var hand = new List<ScarletCard>();
            foreach (var (suit, number) in demoHandSpecs)
            {
                var index = deck.FindIndex(c => c.Suit == suit && c.Number == number);
                if (index >= 0)
                {
                    hand.Add(deck[index]);
                    deck.RemoveAt(index);
                }
            }

            double target = Config.PveFields.Values.FirstOrDefault()?.GoalPoint ?? Config.GameConstants.InitialTargetScore;
            if (target <= 0) target = Config.GameConstants.InitialTargetScore;

            InitializeRound(1, 1, target, deck, null, null, null, hand);
        }

        /// <summary>初始化/重置一个模拟回合。</summary>
        public void InitializeRound(
            int fieldId, int roundIndex, double targetScore,
            IEnumerable<ScarletCard> deckCards,
            IEnumerable<ScarletJoker>? jokers = null,
            int? hands = null,
            int? discards = null,
            IEnumerable<ScarletCard>? initialHand = null)
        {
            var state = new ScarletGameState
            {
                TargetScore = targetScore,
                TotalScore = 0,
                LastScoreAchieved = 0,
                Jokers = jokers?.ToList() ?? new List<ScarletJoker>(),
                DeckCards = deckCards.Select(c => c.Clone()).ToList(),
            };

            int handMod = state.Jokers.Sum(j => j.GetHandLimitModifier());
            int discardsMod = state.Jokers.Sum(j => j.GetDiscardsPerRoundModifier());
            int handsMod = state.Jokers.Sum(j => j.GetHandsPerRoundModifier());
            state.HandsRemaining = Math.Max(1, (hands ?? Config.GameConstants.InitialHands) + handsMod);
            state.DiscardsRemaining = Math.Max(0, (discards ?? Config.GameConstants.InitialDiscards) + discardsMod);

            if (initialHand != null)
            {
                state.HandCards.AddRange(initialHand.Select(c => c.Clone()));
            }
            else
            {
                int limit = Math.Max(1, Config.GameConstants.HandLimit + handMod);
                DrawUpTo(state, limit);
            }

            State = state;
            FieldId = fieldId;
            RoundIndex = roundIndex;
            IsRoundWon = false;
            IsRunEnded = false;
            _initialized = true;
        }

        public void DrawUpTo(ScarletGameState state, int limit)
        {
            while (state.HandCards.Count < limit && state.DeckCards.Count > 0)
            {
                var card = state.DeckCards[0];
                state.DeckCards.RemoveAt(0);
                state.HandCards.Add(card);
            }
        }

        public HandRecognitionSnapshot GetRecognizedHand()
        {
            EnsureInitialized();
            var cards = new List<RecognizedHandCard>(State.HandCards.Count);
            for (int i = 0; i < State.HandCards.Count; i++)
            {
                var c = State.HandCards[i];
                cards.Add(new RecognizedHandCard
                {
                    CardId = c.Id,
                    Suit = c.Suit,
                    Number = c.Number,
                    BuffType = c.BuffType,
                    BuffValue = c.BuffValue,
                    Edition = c.Edition,
                    Seal = c.Seal,
                    Confidence = 1.0,
                    CenterX = 300 + i * 92,
                    CenterY = 620,
                    RawText = c.GetFullName(),
                });
            }

            return new HandRecognitionSnapshot
            {
                Cards = cards,
                HandConfidence = 1.0,
                MinCardConfidence = 1.0,
                RawText = string.Join(" | ", cards.Select(c => c.RawText)),
                CapturedAt = DateTime.Now,
            };
        }

        public GameUiState GetUiState()
        {
            EnsureInitialized();
            return new GameUiState
            {
                FieldId = FieldId,
                RoundIndex = RoundIndex,
                TargetScore = State.TargetScore,
                TotalScore = State.TotalScore,
                HandsRemaining = State.HandsRemaining,
                DiscardsRemaining = State.DiscardsRemaining,
                IsPlayable = IsPlayable,
                IsRoundWon = IsRoundWon,
                IsRunEnded = IsRunEnded,
                StateConfidence = 1.0,
                TargetScoreConfidence = 1.0,
                TotalScoreConfidence = 1.0,
                HandsRemainingConfidence = 1.0,
                RawText = $"Field={FieldId} Round={RoundIndex} Total={State.TotalScore}/{State.TargetScore} Hands={State.HandsRemaining}",
                Jokers = State.Jokers.Select(j => j.Clone()).ToList(),
                HandLevels = new Dictionary<HandType, int>(State.HandLevels),
            };
        }

        /// <summary>按真实规则模拟一次出牌：计分 → 移除手牌进已打出 → 加累计分/扣次数 → 过线即胜 → 未胜补牌。</summary>
        public SimulatedPlayOutcome Play(IReadOnlyList<string> cardIds)
        {
            EnsureInitialized();
            if (SimulateClickFailure)
            {
                SimulateClickFailure = false;
                return new SimulatedPlayOutcome { Executed = false, ErrorMessage = "模拟点击无响应" };
            }
            if (!IsPlayable)
                return new SimulatedPlayOutcome { Executed = false, ErrorMessage = "当前不可出牌" };
            if (cardIds.Count == 0 || cardIds.Distinct(StringComparer.Ordinal).Count() != cardIds.Count)
                return new SimulatedPlayOutcome { Executed = false, ErrorMessage = "选牌为空或存在重复 CardId" };

            var sim = State.Clone();
            var selected = new List<ScarletCard>();
            foreach (var id in cardIds)
            {
                var card = sim.HandCards.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
                if (card == null)
                    return new SimulatedPlayOutcome { Executed = false, ErrorMessage = $"CardId {id} 不在当前手牌中" };
                selected.Add(card);
            }

            var result = _calculator.Calculate(sim, selected, ActualRandomMode);
            if (!result.Valid)
                return new SimulatedPlayOutcome { Executed = false, ErrorMessage = "手牌组合无法识别牌型" };

            // 结算：计分模拟状态接管权威状态（含成长后的知情者/牌型等级/强化变化）
            State = sim;
            var playedSet = new HashSet<string>(cardIds, StringComparer.Ordinal);
            var remaining = State.HandCards.Where(c => !playedSet.Contains(c.Id)).ToList();
            var played = State.HandCards.Where(c => playedSet.Contains(c.Id)).ToList();
            State.PlayedCards.AddRange(played);
            State.HandCards.Clear();
            State.HandCards.AddRange(remaining);

            State.TotalScore += result.FinalScore;
            State.LastScoreAchieved = result.FinalScore;
            if (State.HandsRemaining > 0) State.HandsRemaining--;

            if (State.TotalScore >= State.TargetScore - 1e-9)
            {
                // 过线立即胜利：不再补牌
                IsRoundWon = true;
                IsRunEnded = true;
            }
            else if (State.HandsRemaining > 0)
            {
                DrawUpTo(State, EffectiveHandLimit);
            }
            else
            {
                IsRunEnded = true;
            }

            return new SimulatedPlayOutcome
            {
                Executed = true,
                ActualScore = result.FinalScore,
                ScoreResult = result,
                RoundWon = IsRoundWon,
                RunEnded = IsRunEnded,
            };
        }

        /// <summary>生成标准牌组（不含强化），CardId 全局唯一。</summary>
        public static List<ScarletCard> BuildStandardDeck(int copies = 1)
        {
            var list = new List<ScarletCard>();
            for (int copy = 0; copy < copies; copy++)
            {
                foreach (CardSuit suit in new[] { CardSuit.Spades, CardSuit.Hearts, CardSuit.Diamonds, CardSuit.Clubs })
                {
                    for (int number = 1; number <= 13; number++)
                    {
                        list.Add(new ScarletCard
                        {
                            Id = $"S{copy + 1}-{(int)suit}-{number}",
                            Suit = suit,
                            Number = number,
                        });
                    }
                }
            }
            return list;
        }
    }

    /// <summary>模拟手牌识别器：从模拟世界读取当前手牌；可注入低置信度/失败次数测试重截逻辑。</summary>
    public sealed class SimulatedHandCardRecognizer : IScarletHandCardRecognizer
    {
        private readonly SimulatedScarletWorld _world;

        public SimulatedHandCardRecognizer(SimulatedScarletWorld world)
        {
            _world = world;
        }

        /// <summary>剩余需要返回低置信度的次数（测试用）。</summary>
        public int LowConfidenceAttemptsRemaining { get; set; }

        public Task<HandRecognitionSnapshot> RecognizeAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = _world.GetRecognizedHand();
            if (LowConfidenceAttemptsRemaining > 0)
            {
                LowConfidenceAttemptsRemaining--;
                snapshot = new HandRecognitionSnapshot
                {
                    Cards = snapshot.Cards,
                    HandConfidence = 0.3,
                    MinCardConfidence = 0.3,
                    RawText = snapshot.RawText,
                    CapturedAt = snapshot.CapturedAt,
                };
            }
            return Task.FromResult(snapshot);
        }
    }

    /// <summary>模拟界面状态读取器。</summary>
    public sealed class SimulatedGameStateReader : IGameStateReader
    {
        private readonly SimulatedScarletWorld _world;

        public SimulatedGameStateReader(SimulatedScarletWorld world)
        {
            _world = world;
        }

        public Task<GameUiState> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_world.GetUiState());
        }
    }

    /// <summary>模拟出牌执行器：将 CardId 映射为最新模拟手牌坐标并调用模拟世界结算。</summary>
    public sealed class SimulatedPlayCardExecutor : IPlayCardExecutor
    {
        private readonly SimulatedScarletWorld _world;

        public SimulatedPlayCardExecutor(SimulatedScarletWorld world)
        {
            _world = world;
        }

        public Task<ScarletPlayExecutionResult> PlayCardsAsync(IReadOnlyList<string> cardIds, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = _world.GetRecognizedHand();

            // 坐标只在执行前按最新手牌位置解析，保证补牌/重排后不会点到旧坐标
            var positions = new List<ScarletPoint>();
            foreach (var id in cardIds)
            {
                var card = snapshot.FindCard(id);
                if (card == null)
                {
                    return Task.FromResult(new ScarletPlayExecutionResult
                    {
                        Executed = false,
                        ErrorMessage = $"CardId {id} 不在最新识别手牌中，放弃点击",
                    });
                }
                positions.Add(new ScarletPoint(card.CenterX, card.CenterY));
            }

            var outcome = _world.Play(cardIds);
            return Task.FromResult(new ScarletPlayExecutionResult
            {
                Executed = outcome.Executed,
                ErrorMessage = outcome.ErrorMessage,
                ClickedCardIds = outcome.Executed ? cardIds.ToList() : new List<string>(),
                ClickedPositions = positions,
            });
        }
    }

    /// <summary>模拟稳定等待器：真实实现将基于界面锚点与连续稳定帧，这里直接返回。</summary>
    public sealed class ImmediateStabilityWaiter : IScarletStabilityWaiter
    {
        public Task WaitStableAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}