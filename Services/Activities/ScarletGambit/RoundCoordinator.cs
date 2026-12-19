using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Infrastructure.ScarletGambit;
using TrustSP.Models.ScarletGambit;

namespace TrustSP.Services.Activities.ScarletGambit
{
    /// <summary>
    /// 一次自动出牌的流程编排（应用服务）：
    /// 等待稳定 → 同步回合状态 → 识别手牌（低置信度重截）→ 生成不可变快照+版本号 →
    /// 只调用一次 PlayStrategyFacade → 执行前校验 → CardId 映射最新坐标执行 →
    /// 等待结果并对账（确定性候选预测≠实际则暂停并全量重扫）→ 未过线等待补牌进入下一循环 / 已过线立即结束。
    /// 手牌识别器不直接调用策略，识别、策略、执行都可分别替换与测试。
    /// </summary>
    public sealed class RoundCoordinator
    {
        private readonly IScarletConfigRepository _configRepo;
        private readonly PlayStrategyFacade _facade;
        private readonly IScarletHandCardRecognizer _handRecognizer;
        private readonly IPlayCardExecutor _playExecutor;
        private readonly IGameStateReader _stateReader;
        private readonly IScarletStabilityWaiter _stabilityWaiter;
        private readonly ScarletCoordinatorOptions _options;
        private readonly ScarletScoreCalculator _calculator;

        private readonly List<DecisionTraceRecord> _decisionHistory = new();
        private readonly object _historyLock = new();

        private volatile bool _paused;
        private TaskCompletionSource<bool> _resumeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ScarletAutomationState _state = ScarletAutomationState.Idle;
        private PlayDecision? _lastDecision;
        private string _lastDecisionSummary = string.Empty;
        private string _lastHandText = string.Empty;
        private string _lastReachabilityText = string.Empty;

        public RoundCoordinator(
            IScarletConfigRepository configRepository,
            PlayStrategyFacade facade,
            IScarletHandCardRecognizer handRecognizer,
            IPlayCardExecutor playExecutor,
            IGameStateReader stateReader,
            IScarletStabilityWaiter stabilityWaiter,
            ScarletCoordinatorOptions? options = null)
        {
            _configRepo = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
            _facade = facade ?? throw new ArgumentNullException(nameof(facade));
            _handRecognizer = handRecognizer ?? throw new ArgumentNullException(nameof(handRecognizer));
            _playExecutor = playExecutor ?? throw new ArgumentNullException(nameof(playExecutor));
            _stateReader = stateReader ?? throw new ArgumentNullException(nameof(stateReader));
            _stabilityWaiter = stabilityWaiter ?? throw new ArgumentNullException(nameof(stabilityWaiter));
            _options = options ?? new ScarletCoordinatorOptions();
            _calculator = new ScarletScoreCalculator(_configRepo.Current);
        }

        public ScarletLedger Ledger { get; } = new();
        public ScarletAutomationState State => _state;
        public bool IsPaused => _paused;
        public PlayDecision? LastDecision => _lastDecision;
        public ScarletCoordinatorOptions Options => _options;

        public IReadOnlyList<DecisionTraceRecord> DecisionHistory
        {
            get { lock (_historyLock) return _decisionHistory.ToList(); }
        }

        public event Action<ScarletAutomationState>? StateChanged;
        public event Action<ScarletAutomationLogEntry>? LogEmitted;
        public event Action<PlayDecision>? DecisionMade;
        public event Action<DecisionTraceRecord>? DecisionCompleted;
        public event Action<ScarletRoundSnapshot>? RoundUpdated;

        public void Pause()
        {
            if (_state != ScarletAutomationState.Running) return;
            _paused = true;
            _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            SetState(ScarletAutomationState.Paused);
        }

        public void Resume()
        {
            _paused = false;
            _resumeTcs.TrySetResult(true);
            if (_state == ScarletAutomationState.Paused)
                SetState(ScarletAutomationState.Running);
        }

        public void Stop()
        {
            _paused = false;
            _resumeTcs.TrySetResult(true);
            if (_state is ScarletAutomationState.Running or ScarletAutomationState.Paused)
                SetState(ScarletAutomationState.Stopped);
        }

        public void Reset()
        {
            _paused = false;
            _resumeTcs.TrySetResult(true);
            lock (_historyLock) _decisionHistory.Clear();
            Ledger.Reset();
            _lastDecision = null;
            _lastDecisionSummary = string.Empty;
            _lastHandText = string.Empty;
            _lastReachabilityText = string.Empty;
            SetState(ScarletAutomationState.Idle);
            RaiseRoundUpdated();
        }

        public ScarletRoundSnapshot BuildSnapshot()
        {
            var config = _configRepo.Current;
            return new ScarletRoundSnapshot
            {
                FieldId = Ledger.FieldId,
                RoundIndex = Ledger.RoundIndex,
                TargetScore = Ledger.State.TargetScore,
                TotalScore = Ledger.State.TotalScore,
                NeedScore = Math.Max(0, Ledger.State.TargetScore - Ledger.State.TotalScore),
                HandsRemaining = Ledger.State.HandsRemaining,
                DiscardsRemaining = Ledger.State.DiscardsRemaining,
                EffectiveHandLimit = Ledger.ComputeEffectiveHandLimit(config),
                RoundWon = Ledger.RoundWon,
                RoundEnded = Ledger.RoundEnded,
                HandText = _lastHandText,
                ReachabilityText = _lastReachabilityText,
                LastDecisionSummary = _lastDecisionSummary,
                LastDecision = _lastDecision,
            };
        }

        /// <summary>自动出牌主循环：循环执行单步直到过线/回合结束/异常/取消。</summary>
        public async Task RunAsync(CancellationToken ct)
        {
            if (_state == ScarletAutomationState.Running) return;
            SetState(ScarletAutomationState.Running);

            try
            {
                int steps = 0;
                while (!ct.IsCancellationRequested && steps < Math.Max(1, _options.MaxStepsPerRun))
                {
                    await WaitIfPausedAsync(ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;

                    var decision = await RunSingleStepAsync(ct).ConfigureAwait(false);
                    if (decision == null)
                    {
                        // 非重试型终止：异常已置 Faulted，或回合已结束
                        if (_state == ScarletAutomationState.Faulted || Ledger.RoundEnded) break;
                        // 其他情况（如重试额度耗尽）由单步内部处理；继续下一轮保护性检查
                        if (_state != ScarletAutomationState.Running) break;
                        continue;
                    }

                    steps++;
                    if (Ledger.RoundEnded) break;
                }

                if (_state == ScarletAutomationState.Running)
                    SetState(Ledger.RoundEnded ? ScarletAutomationState.Completed : ScarletAutomationState.Stopped);
            }
            catch (OperationCanceledException)
            {
                SetState(ScarletAutomationState.Stopped);
            }
            catch (Exception ex)
            {
                EmitLog("ERROR", $"自动出牌流程异常：{ex.Message}");
                SetState(ScarletAutomationState.Faulted);
            }
        }

        /// <summary>
        /// 执行一轮闭环（识别→决策→校验→出牌→对账）。
        /// 返回本次完成对账的决策；返回 null 表示回合结束或发生异常并已停止。
        /// </summary>
        public async Task<PlayDecision?> RunSingleStepAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Ledger.RoundEnded)
            {
                if (Ledger.RoundWon) EmitLog("INFO", "本回合已过线胜利，不再执行后续出牌");
                return null;
            }

            int decisionRetries = 0;
            int notPlayableRetries = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var config = _configRepo.Current;

                // ── 1) 等待回合稳定 ──
                await _stabilityWaiter.WaitStableAsync(ct).ConfigureAwait(false);

                // ── 2) 同步回合状态 ──
                var ui = await ReadUiWithRetryAsync(ct).ConfigureAwait(false);
                if (ui == null)
                {
                    EmitLog("ERROR", "界面状态读数置信度不足，停止自动操作");
                    SetState(ScarletAutomationState.Faulted);
                    return null;
                }

                SyncRound(ui, config, out bool roundEndedFromUi);
                if (roundEndedFromUi || Ledger.RoundEnded)
                {
                    EmitLog("INFO", Ledger.RoundWon ? "检测到本回合已过线胜利，结束自动出牌" : "检测到本回合已结束");
                    RaiseRoundUpdated();
                    SetState(ScarletAutomationState.Completed);
                    return null;
                }

                if (!ui.IsPlayable)
                {
                    notPlayableRetries++;
                    EmitLog("WARN", $"界面当前不可出牌（第 {notPlayableRetries}/{_options.MaxNotPlayableRetries} 次等待）");
                    if (notPlayableRetries > _options.MaxNotPlayableRetries)
                    {
                        EmitLog("ERROR", "界面长时间不可出牌，停止自动操作");
                        SetState(ScarletAutomationState.Faulted);
                        return null;
                    }
                    continue;
                }

                // ── 3) 识别手牌（低置信度重截，不交给策略）──
                var snapshot = await RecognizeWithRetryAsync(ct).ConfigureAwait(false);
                if (snapshot == null)
                {
                    EmitLog("ERROR", "手牌识别置信度不足，停止自动操作（不出牌）");
                    SetState(ScarletAutomationState.Faulted);
                    return null;
                }

                _lastHandText = snapshot.ToHandText();
                Ledger.ApplyHandSnapshot(snapshot.Cards.Select(c => c.ToCard()).ToList());

                // ── 4) 生成不可变快照 + 状态版本号 ──
                int effectiveLimit = Ledger.ComputeEffectiveHandLimit(config);
                if (snapshot.Cards.Count > effectiveLimit)
                    EmitLog("WARN", $"识别到手牌 {snapshot.Cards.Count} 张，超过当前有效手牌上限 {effectiveLimit} 张");

                var ctx = PlayDecisionContext.Create(
                    config, Ledger.State, _facade.Options,
                    Ledger.FieldId, Ledger.RoundIndex, Ledger.StateVersion, effectiveLimit);

                // ── 5) 调用策略门面（唯一入口，只调用一次）──
                var sw = Stopwatch.StartNew();
                PlayDecision decision;
                try
                {
                    decision = _facade.Decide(ctx);
                }
                catch (Exception ex)
                {
                    EmitLog("ERROR", $"策略决策失败：{ex.Message}");
                    SetState(ScarletAutomationState.Faulted);
                    return null;
                }
                sw.Stop();

                decision.Trace!.RecognitionConfidence = snapshot.HandConfidence;
                decision.Trace.RecognitionRawText = snapshot.RawText;

                _lastDecision = decision;
                _lastReachabilityText = ScarletCardText.GetReachabilityText(decision.Reachability);
                _lastDecisionSummary =
                    $"{ScarletCardText.GetHandTypeName(decision.HandType)} [{string.Join(",", decision.SelectedCardIds)}] " +
                    $"期望 {decision.ExpectedScore:0.##}（{decision.MinScore:0.##}~{decision.MaxScore:0.##}） " +
                    $"过线概率 {decision.ClearProbability:P0} · {_lastReachabilityText}";
                DecisionMade?.Invoke(decision);

                EmitLog("INFO",
                    $"[决策] 候选 {decision.Trace.TotalCandidateCount} 个，耗时 {sw.ElapsedMilliseconds}ms；{_lastDecisionSummary}；{decision.Reason}");
                if (sw.ElapsedMilliseconds >= 20000)
                    EmitLog("WARN", $"决策耗时 {sw.ElapsedMilliseconds}ms 已接近/超过 20 秒操作倒计时");

                // ── 6) 执行前校验 ──
                if (!ValidateBeforePlay(decision, ctx, snapshot, config, out string validationError))
                {
                    decisionRetries++;
                    EmitLog("WARN", $"执行前校验未通过：{validationError}；放弃旧决策，重新识别（{decisionRetries}/{_options.MaxDecisionRetries}）");
                    if (decisionRetries > _options.MaxDecisionRetries) return Fault("执行前校验连续失败");
                    continue;
                }

                // 再次读取界面，确认状态未变化
                var preUi = await ReadUiWithRetryAsync(ct).ConfigureAwait(false);
                if (preUi == null) return Fault("出牌前界面状态置信度不足");
                if (!IsUiConsistentWithContext(preUi, ctx, out string preMismatch))
                {
                    decisionRetries++;
                    EmitLog("WARN", $"执行前状态已变化：{preMismatch}；放弃旧决策，重新识别（{decisionRetries}/{_options.MaxDecisionRetries}）");
                    if (decisionRetries > _options.MaxDecisionRetries) return Fault("执行前状态持续变化");
                    continue;
                }

                // ── 7) 执行出牌：CardId → 最新坐标 ──
                var execResult = await _playExecutor.PlayCardsAsync(decision.SelectedCardIds, ct).ConfigureAwait(false);
                if (!execResult.Executed)
                {
                    decisionRetries++;
                    EmitLog("WARN", $"出牌未生效：{execResult.ErrorMessage}；重新识别，不连续盲点（{decisionRetries}/{_options.MaxDecisionRetries}）");
                    if (decisionRetries > _options.MaxDecisionRetries) return Fault("点击后界面持续无变化");
                    continue;
                }
                EmitLog("DEBUG", $"已点击 CardId=[{string.Join(",", execResult.ClickedCardIds)}] 坐标=" +
                                 string.Join(" ", execResult.ClickedPositions.Select(p => $"({p.X:0},{p.Y:0})")));

                // ── 8) 等待结果并对账 ──
                await _stabilityWaiter.WaitStableAsync(ct).ConfigureAwait(false);
                var postUi = await ReadUiWithRetryAsync(ct).ConfigureAwait(false);
                if (postUi == null)
                {
                    return await FaultAndRescanAsync("出牌后界面状态置信度不足，暂停并全量重扫", null, decision, null, ct).ConfigureAwait(false);
                }

                double actualScore = postUi.TotalScore - ctx.TotalScore;
                bool uiUnchanged = postUi.TotalScore <= ctx.TotalScore + 1e-9
                                   && postUi.HandsRemaining == ctx.HandsRemaining
                                   && !postUi.IsRoundWon;
                if (uiUnchanged)
                {
                    decisionRetries++;
                    EmitLog("WARN", $"点击后界面无变化（累计分/次数未更新）；重新识别，不连续盲点（{decisionRetries}/{_options.MaxDecisionRetries}）");
                    if (decisionRetries > _options.MaxDecisionRetries)
                        return await FaultAndRescanAsync("点击后界面持续无变化", postUi, decision, actualScore, ct).ConfigureAwait(false);
                    continue;
                }

                bool deterministic = Math.Abs(decision.MinScore - decision.MaxScore) < 1e-9;
                bool matched = deterministic
                    ? Math.Abs(actualScore - decision.ExpectedScore) < 1e-6
                    : actualScore >= decision.MinScore - 1e-6 && actualScore <= decision.MaxScore + 1e-6;

                if (!matched)
                {
                    string detail = deterministic
                        ? $"确定性候选预测 {decision.ExpectedScore:0.##} 与实际 {actualScore:0.##} 不一致"
                        : $"随机候选实际 {actualScore:0.##} 超出预测范围 [{decision.MinScore:0.##}, {decision.MaxScore:0.##}]";
                    return await FaultAndRescanAsync(detail + "；停止后续自动操作并全量重扫", postUi, decision, actualScore, ct).ConfigureAwait(false);
                }

                // 确认入账：按本次决策再模拟一次拿到成长后的状态（确定性候选与实际完全一致）
                var simulatedAfter = ctx.SimulateState();
                var simCards = decision.SelectedCardIds
                    .Select(id => simulatedAfter.HandCards.First(c => string.Equals(c.Id, id, StringComparison.Ordinal)))
                    .ToList();
                _calculator.Calculate(simulatedAfter, simCards, deterministic ? ScarletRandomMode.WorstCase : ScarletRandomMode.Expected);

                Ledger.ApplyConfirmedPlay(decision, simulatedAfter, actualScore);

                // 字段级对账：账本与界面读数冲突时按字段置信度分别处理
                double th = _options.FieldConfidenceThreshold;
                double resolvedTotal = ScarletLedger.ReconcileField("累计分", Ledger.State.TotalScore, postUi.TotalScore,
                    postUi.TotalScoreConfidence, th, out string? totalNote);
                double resolvedHands = ScarletLedger.ReconcileField("剩余出牌", Ledger.State.HandsRemaining, postUi.HandsRemaining,
                    postUi.HandsRemainingConfidence, th, out string? handsNote);
                double resolvedTarget = ScarletLedger.ReconcileField("目标分", Ledger.State.TargetScore, postUi.TargetScore,
                    postUi.TargetScoreConfidence, th, out string? targetNote);
                if (totalNote != null) EmitLog("WARN", totalNote);
                if (handsNote != null) EmitLog("WARN", handsNote);
                if (targetNote != null) EmitLog("WARN", targetNote);

                Ledger.ApplyUiState((int)Math.Round(resolvedTotal), (int)Math.Round(resolvedHands), resolvedTarget, postUi.IsRoundWon);

                // 回放记录补全
                var trace = decision.Trace!;
                trace.ActualPlayedCardIds = string.Join(",", execResult.ClickedCardIds);
                trace.ActualScore = actualScore;
                trace.PredictedScore = decision.ExpectedScore;
                trace.ReconciledTotalScore = Ledger.State.TotalScore;
                trace.ReconciledHandsRemaining = Ledger.State.HandsRemaining;
                trace.ReconciledMatched = true;
                AddHistory(trace);
                DecisionCompleted?.Invoke(trace);

                EmitLog("INFO",
                    $"[对账] 匹配：预测 {decision.ExpectedScore:0.##} / 实际 {actualScore:0.##}；累计 {Ledger.State.TotalScore:0.##}/{Ledger.State.TargetScore:0.##}，剩余出牌 {Ledger.State.HandsRemaining}");
                RaiseRoundUpdated();

                if (Ledger.RoundWon)
                {
                    EmitLog("INFO", $"已过线（累计 {Ledger.State.TotalScore:0.##} ≥ 目标 {Ledger.State.TargetScore:0.##}），立即结束本回合自动出牌，不执行任何额外操作");
                    SetState(ScarletAutomationState.Completed);
                    return decision;
                }
                if (Ledger.RoundEnded)
                {
                    EmitLog("WARN", "出牌次数已用尽仍未过线，本回合结束");
                    SetState(ScarletAutomationState.Completed);
                    return decision;
                }

                EmitLog("INFO", $"未过线：尚需 {Math.Max(0, Ledger.State.TargetScore - Ledger.State.TotalScore):0.##}，剩余出牌 {Ledger.State.HandsRemaining}；等待补牌稳定后重新识别");
                return decision;
            }
        }

        // ─────────────────────────── 内部流程 ───────────────────────────

        private async Task WaitIfPausedAsync(CancellationToken ct)
        {
            while (_paused)
            {
                var task = _resumeTcs.Task;
                if (!task.IsCompleted)
                    await task.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        private async Task<GameUiState?> ReadUiWithRetryAsync(CancellationToken ct)
        {
            double th = _options.FieldConfidenceThreshold;
            for (int attempt = 1; attempt <= Math.Max(1, _options.MaxRecognizeAttempts); attempt++)
            {
                var ui = await _stateReader.ReadAsync(ct).ConfigureAwait(false);
                bool ok = ui != null
                          && ui.StateConfidence >= th
                          && ui.TotalScoreConfidence >= th
                          && ui.HandsRemainingConfidence >= th
                          && ui.TargetScoreConfidence >= th;
                if (ok) return ui;

                EmitLog("WARN", $"界面回合状态读数置信度不足（第 {attempt}/{_options.MaxRecognizeAttempts} 次），等待后重读");
                await _stabilityWaiter.WaitStableAsync(ct).ConfigureAwait(false);
            }
            return null;
        }

        private async Task<HandRecognitionSnapshot?> RecognizeWithRetryAsync(CancellationToken ct)
        {
            string lastReason = string.Empty;
            for (int attempt = 1; attempt <= Math.Max(1, _options.MaxRecognizeAttempts); attempt++)
            {
                var s = await _handRecognizer.RecognizeAsync(ct).ConfigureAwait(false);
                if (s != null && s.Cards.Count > 0
                    && s.HandConfidence >= _options.MinHandConfidence
                    && s.MinCardConfidence >= _options.MinCardConfidence)
                    return s;

                lastReason = s == null || s.Cards.Count == 0
                    ? "未识别到手牌"
                    : $"整手置信度 {s.HandConfidence:P0}，最低单牌置信度 {s.MinCardConfidence:P0}";
                EmitLog("WARN", $"手牌识别置信度不足（{lastReason}），第 {attempt}/{_options.MaxRecognizeAttempts} 次，重新截图");
                if (attempt < _options.MaxRecognizeAttempts)
                    await _stabilityWaiter.WaitStableAsync(ct).ConfigureAwait(false);
            }
            EmitLog("ERROR", $"手牌识别重试耗尽：{lastReason}");
            return null;
        }

        /// <summary>
        /// 同步回合状态：新回合初始化账本（累计分归零、目标分查表并核验界面）；
        /// 同一回合则按字段置信度对账。
        /// </summary>
        private void SyncRound(GameUiState ui, ScarletGambitConfig config, out bool ended)
        {
            ended = false;
            bool isNewRound = Ledger.FieldId != ui.FieldId || Ledger.RoundIndex != ui.RoundIndex || Ledger.StateVersion == 0;

            if (isNewRound)
            {
                double target = ui.TargetScore;
                bool hasTable = config.PveFields.TryGetValue((ui.FieldId, ui.RoundIndex), out var field);
                if (hasTable && field != null && field.GoalPoint > 0)
                {
                    target = field.GoalPoint;
                    if (Math.Abs(ui.TargetScore - field.GoalPoint) > 1e-6)
                    {
                        if (ui.TargetScoreConfidence >= _options.FieldConfidenceThreshold)
                        {
                            EmitLog("WARN", $"目标分与配置表不一致：界面 {ui.TargetScore:0.##} / 表 {field.GoalPoint:0.##}（置信度 {ui.TargetScoreConfidence:P0}），采纳界面值");
                            target = ui.TargetScore;
                        }
                        else
                        {
                            EmitLog("WARN", $"目标分与配置表不一致：界面 {ui.TargetScore:0.##} / 表 {field.GoalPoint:0.##}（置信度 {ui.TargetScoreConfidence:P0} 低于阈值），采纳配置表值");
                        }
                    }
                }

                var initial = new ScarletGameState();
                if (ui.Jokers != null)
                    initial.Jokers = ui.Jokers.Select(j => j.Clone()).ToList();
                if (ui.HandLevels != null)
                {
                    foreach (var kv in ui.HandLevels)
                        initial.HandLevels[kv.Key] = kv.Value;
                }

                // 默认次数 = 配置初始值 + 知情者修正
                initial.HandsRemaining = Math.Max(1,
                    config.GameConstants.InitialHands + initial.Jokers.Sum(j => j.GetHandsPerRoundModifier()));
                initial.DiscardsRemaining = Math.Max(0,
                    config.GameConstants.InitialDiscards + initial.Jokers.Sum(j => j.GetDiscardsPerRoundModifier()));

                Ledger.InitializeRound(ui.FieldId, ui.RoundIndex, target, initial);
                EmitLog("INFO", $"新回合开始：Field={ui.FieldId} Round={ui.RoundIndex} 目标分={target:0.##} 规则版本={ScarletGambitConfig.RuleVersion}");

                // 新回合默认累计 0、次数为配置值；若界面高置信读数不同（中途进入/次数被小丑修正），按字段对账采纳
                double thNew = _options.FieldConfidenceThreshold;
                double newTotal = ScarletLedger.ReconcileField("累计分", Ledger.State.TotalScore, ui.TotalScore,
                    ui.TotalScoreConfidence, thNew, out string? newTotalNote);
                double newHands = ScarletLedger.ReconcileField("剩余出牌", Ledger.State.HandsRemaining, ui.HandsRemaining,
                    ui.HandsRemainingConfidence, thNew, out string? newHandsNote);
                double newTarget = ScarletLedger.ReconcileField("目标分", Ledger.State.TargetScore, ui.TargetScore,
                    ui.TargetScoreConfidence, thNew, out string? newTargetNote);
                if (newTotalNote != null) EmitLog("WARN", newTotalNote);
                if (newHandsNote != null) EmitLog("WARN", newHandsNote);
                if (newTargetNote != null) EmitLog("WARN", newTargetNote);
                Ledger.ApplyUiState((int)Math.Round(newTotal), (int)Math.Round(newHands), newTarget, ui.IsRoundWon);
                if (ui.HandsRemainingConfidence >= thNew && Ledger.State.DiscardsRemaining != ui.DiscardsRemaining)
                {
                    Ledger.State.DiscardsRemaining = ui.DiscardsRemaining;
                    Ledger.BumpVersion();
                }
            }
            else
            {
                double th = _options.FieldConfidenceThreshold;
                double resolvedTarget = ScarletLedger.ReconcileField("目标分", Ledger.State.TargetScore, ui.TargetScore,
                    ui.TargetScoreConfidence, th, out string? targetNote);
                double resolvedTotal = ScarletLedger.ReconcileField("累计分", Ledger.State.TotalScore, ui.TotalScore,
                    ui.TotalScoreConfidence, th, out string? totalNote);
                double resolvedHands = ScarletLedger.ReconcileField("剩余出牌", Ledger.State.HandsRemaining, ui.HandsRemaining,
                    ui.HandsRemainingConfidence, th, out string? handsNote);
                if (targetNote != null) EmitLog("WARN", targetNote);
                if (totalNote != null) EmitLog("WARN", totalNote);
                if (handsNote != null) EmitLog("WARN", handsNote);

                // 界面上仍显示可出牌，但账本认为已结束 → 以界面为准重开该回合（新一局或重进）
                if (Ledger.RoundEnded && !ui.IsRoundWon && ui.IsPlayable)
                {
                    EmitLog("WARN", $"账本记录上一回合已结束，但界面显示仍可出牌，重置为界面状态继续：累计 {ui.TotalScore:0.##}，剩余次数 {ui.HandsRemaining}");
                    var initial = new ScarletGameState();
                    if (ui.Jokers != null) initial.Jokers = ui.Jokers.Select(j => j.Clone()).ToList();
                    if (ui.HandLevels != null)
                        foreach (var kv in ui.HandLevels) initial.HandLevels[kv.Key] = kv.Value;
                    initial.TotalScore = ui.TotalScore;
                    initial.HandsRemaining = ui.HandsRemaining;
                    initial.DiscardsRemaining = ui.DiscardsRemaining;
                    Ledger.InitializeRound(ui.FieldId, ui.RoundIndex, resolvedTarget, initial);
                    Ledger.State.TotalScore = ui.TotalScore;
                    Ledger.ApplyHandSnapshot(new List<ScarletCard>());
                    Ledger.BumpVersion();
                }
                else
                {
                    Ledger.ApplyUiState((int)Math.Round(resolvedTotal), (int)Math.Round(resolvedHands), resolvedTarget, ui.IsRoundWon);
                    if (Ledger.State.DiscardsRemaining != ui.DiscardsRemaining)
                    {
                        Ledger.State.DiscardsRemaining = ui.DiscardsRemaining;
                        Ledger.BumpVersion();
                    }
                }
            }

            ended = ui.IsRunEnded || ui.IsRoundWon || Ledger.RoundEnded;
            RaiseRoundUpdated();
        }

        private bool ValidateBeforePlay(PlayDecision decision, PlayDecisionContext ctx, HandRecognitionSnapshot snapshot,
            ScarletGambitConfig config, out string error)
        {
            error = string.Empty;
            if (decision.StateVersion != Ledger.StateVersion)
            {
                error = $"状态版本过期（决策 v{decision.StateVersion}，当前 v{Ledger.StateVersion}）";
                return false;
            }
            if (decision.SelectedCardIds.Count == 0)
            {
                error = "选牌为空";
                return false;
            }
            if (decision.SelectedCardIds.Distinct(StringComparer.Ordinal).Count() != decision.SelectedCardIds.Count)
            {
                error = "选牌包含重复 CardId";
                return false;
            }
            int maxSelectable = Math.Min(_facade.Options.MaxCardsPerPlay, ctx.EffectiveHandLimit);
            if (decision.SelectedCardIds.Count > maxSelectable)
            {
                error = $"选牌数量 {decision.SelectedCardIds.Count} 超过上限 {maxSelectable}";
                return false;
            }
            foreach (var id in decision.SelectedCardIds)
            {
                if (snapshot.FindCard(id) == null)
                {
                    error = $"CardId {id} 不在最新识别手牌中";
                    return false;
                }
                if (!Ledger.State.HandCards.Any(c => string.Equals(c.Id, id, StringComparison.Ordinal)))
                {
                    error = $"CardId {id} 不在账本手牌中";
                    return false;
                }
            }
            if (Ledger.State.HandsRemaining <= 0 || Ledger.RoundEnded)
            {
                error = "当前已不可出牌（次数耗尽或回合结束）";
                return false;
            }
            return true;
        }

        private bool IsUiConsistentWithContext(GameUiState ui, PlayDecisionContext ctx, out string mismatch)
        {
            mismatch = string.Empty;
            if (!ui.IsPlayable)
            {
                mismatch = "界面已不可出牌";
                return false;
            }
            if (ui.FieldId != ctx.FieldId || ui.RoundIndex != ctx.RoundIndex)
            {
                mismatch = $"回合切换（决策 Field={ctx.FieldId}/Round={ctx.RoundIndex}，当前 Field={ui.FieldId}/Round={ui.RoundIndex}）";
                return false;
            }
            double th = _options.FieldConfidenceThreshold;
            if (ui.TotalScoreConfidence >= th && Math.Abs(ui.TotalScore - ctx.TotalScore) > 1e-6)
            {
                mismatch = $"累计分变化（决策 {ctx.TotalScore:0.##}，当前 {ui.TotalScore:0.##}）";
                return false;
            }
            if (ui.HandsRemainingConfidence >= th && ui.HandsRemaining != ctx.HandsRemaining)
            {
                mismatch = $"剩余出牌次数变化（决策 {ctx.HandsRemaining}，当前 {ui.HandsRemaining}）";
                return false;
            }
            return true;
        }

        private PlayDecision? Fault(string message)
        {
            EmitLog("ERROR", message + "；停止自动操作");
            SetState(ScarletAutomationState.Faulted);
            return null;
        }

        /// <summary>预测与实际不符等故障：记录回放、全量重扫（界面读数 + 手牌）后停止自动操作。</summary>
        private async Task<PlayDecision?> FaultAndRescanAsync(string detail, GameUiState? postUi,
            PlayDecision decision, double? actualScore, CancellationToken ct)
        {
            EmitLog("ERROR", detail);

            var trace = decision.Trace;
            if (trace != null)
            {
                trace.ActualPlayedCardIds = string.Join(",", decision.SelectedCardIds);
                trace.ActualScore = actualScore;
                trace.PredictedScore = decision.ExpectedScore;
                trace.ReconciledMatched = false;
                AddHistory(trace);
                DecisionCompleted?.Invoke(trace);
            }

            // 全量重扫：以界面高置信字段同步账本，并重新识别手牌
            try
            {
                var ui = postUi ?? await _stateReader.ReadAsync(ct).ConfigureAwait(false);
                if (ui != null)
                {
                    double th = _options.FieldConfidenceThreshold;
                    int total = (int)Math.Round(ScarletLedger.ReconcileField("累计分(重扫)", Ledger.State.TotalScore, ui.TotalScore,
                        ui.TotalScoreConfidence, th, out string? n1));
                    int hands = (int)Math.Round(ScarletLedger.ReconcileField("剩余出牌(重扫)", Ledger.State.HandsRemaining, ui.HandsRemaining,
                        ui.HandsRemainingConfidence, th, out string? n2));
                    double target = ScarletLedger.ReconcileField("目标分(重扫)", Ledger.State.TargetScore, ui.TargetScore,
                        ui.TargetScoreConfidence, th, out string? n3);
                    if (n1 != null) EmitLog("WARN", n1);
                    if (n2 != null) EmitLog("WARN", n2);
                    if (n3 != null) EmitLog("WARN", n3);
                    Ledger.ApplyUiState(total, hands, target, ui.IsRoundWon);
                }

                var snapshot = await _handRecognizer.RecognizeAsync(ct).ConfigureAwait(false);
                if (snapshot != null && snapshot.Cards.Count > 0)
                {
                    Ledger.ApplyHandSnapshot(snapshot.Cards.Select(c => c.ToCard()).ToList());
                    _lastHandText = snapshot.ToHandText();
                    EmitLog("INFO", $"全量重扫完成：手牌 {_lastHandText}；账本累计 {Ledger.State.TotalScore:0.##}/{Ledger.State.TargetScore:0.##}，剩余次数 {Ledger.State.HandsRemaining}");
                }
            }
            catch (Exception ex)
            {
                EmitLog("WARN", $"全量重扫期间出现异常：{ex.Message}");
            }

            RaiseRoundUpdated();
            SetState(ScarletAutomationState.Faulted);
            return null;
        }

        private void AddHistory(DecisionTraceRecord trace)
        {
            lock (_historyLock)
            {
                _decisionHistory.Add(trace);
                if (_decisionHistory.Count > 200)
                    _decisionHistory.RemoveAt(0);
            }
        }

        private void RaiseRoundUpdated() => RoundUpdated?.Invoke(BuildSnapshot());

        private void SetState(ScarletAutomationState state)
        {
            if (_state == state) return;
            _state = state;
            StateChanged?.Invoke(state);
        }

        private void EmitLog(string level, string message)
        {
            LogEmitted?.Invoke(new ScarletAutomationLogEntry
            {
                Time = DateTime.Now,
                Level = level,
                Message = message,
            });
        }
    }
}