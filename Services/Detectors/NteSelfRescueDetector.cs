using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers;
using TrustSP.Models;
using TrustSP.Services.Game;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Detectors
{
    /// <summary>
    /// 自救识别的场景（一次扫描只会落到其中一个）。
    /// 判定优先级就是这里的书写顺序：主界面 → 对话 → 弹窗 → 返回类 → 战斗。
    /// </summary>
    public enum SelfRescueScene
    {
        Unknown = 0,
        /// <summary>气泡命中 = 主界面（副本内没有气泡；房子只在城镇出现，降级为证据）。</summary>
        MainUi,
        /// <summary>手机/终端面板（暂停面板）：相机 + 螺丝 同时满分是它的底栏特征 → 按 ESC 关掉。</summary>
        Panel,
        /// <summary>禁止 / 对话 / 跳过 → 按 F。</summary>
        Dialogue,
        /// <summary>确定 / 关闭 / 点击空白 → 点模板中心。</summary>
        Popup,
        /// <summary>退出 / 背包 / 都市大亨 → 按 ESC。</summary>
        BackUi,
        /// <summary>剩余敌人（战斗中常驻）→ 按 ESC 开暂停菜单，再走退出链路。</summary>
        Combat
    }

    /// <summary>单个命中项。Box 为全帧绝对坐标。</summary>
    public sealed record SelfRescueHit(string Group, string Label, double Score, Rect Box);

    /// <summary>
    /// 一次全量扫描的结果。
    /// Scores 里是本次所有模板的原始分数（含未达阈值的），日志/排障全看它。
    /// </summary>
    public sealed record SelfRescueObservation(
        SelfRescueScene Scene,
        SelfRescueHit? Target,
        IReadOnlyDictionary<string, double> Scores,
        IReadOnlyList<SelfRescueHit> Hits)
    {
        public bool IsMainUi => Scene == SelfRescueScene.MainUi;

        public double HouseScore => ScoreOf("Nte_SelfRescue_House");
        public double BubbleScore => ScoreOf("Nte_SelfRescue_Bubble");
        public double CameraScore => ScoreOf("Nte_Camera");
        public double SettingsScore => ScoreOf("Nte_Settings");

        public double ScoreOf(string group) => Scores.TryGetValue(group, out var s) ? s : -1;

        /// <summary>把 ≥min 的项按高到低排成「相机1.00 螺丝0.99 房子0.61」，供日志使用。</summary>
        public string DescribeVisible(double min = 0.5)
        {
            var parts = Scores
                .Where(kv => kv.Value >= min)
                .OrderByDescending(kv => kv.Value)
                .Select(kv => $"{NteSelfRescueDetector.LabelOf(kv.Key)}{kv.Value:F2}")
                .ToList();
            return parts.Count == 0 ? "无（全部低于阈值）" : string.Join(" ", parts);
        }

        /// <summary>决策依据的一句话：谁让这次扫描落到这个场景。</summary>
        public string DescribeWhy()
        {
            return Scene switch
            {
                SelfRescueScene.MainUi => $"气泡{BubbleScore:F2} 命中（房子{HouseScore:F2}，仅参考）",
                SelfRescueScene.Panel => $"相机{CameraScore:F2}+螺丝{SettingsScore:F2} 同时满分 = 手机/暂停面板",
                SelfRescueScene.Dialogue => $"命中「{Target?.Label}」{Target?.Score:F2}",
                SelfRescueScene.Popup => $"命中「{Target?.Label}」{Target?.Score:F2}",
                SelfRescueScene.BackUi => $"命中「{Target?.Label}」{Target?.Score:F2}",
                SelfRescueScene.Combat => $"命中「{Target?.Label}」{Target?.Score:F2}",
                _ => $"没有任何模板达到阈值（最高可见：{DescribeVisible()}）"
            };
        }
    }

    /// <summary>
    /// 主界面 / 自救图集（Assets\Nte_MainInterfaceSelfRescue）。
    /// 单独成一个类，是为了不改动 SpriteAtlasTemplateServiceBase.cs 与旧的 Nte_Macro 图集。
    /// </summary>
    public sealed class NteSelfRescueTemplateService : SpriteAtlasTemplateServiceBase
    {
        public NteSelfRescueTemplateService(ILogService logService)
            : base("Nte_MainInterfaceSelfRescue", "主界面自救", logService) { }
    }

    /// <summary>
    /// 主界面 + 自救判定器：一帧进、一个场景出，无状态、无副作用（不做任何输入）。
    /// [坐标] ROI 全部是 1080P 逻辑坐标，调用前帧必须已由 SyncNteRenderFrame 归一化（AutomationService 保证）。
    /// [判据] 气泡 = 主界面（副本内没有气泡）。相机/螺丝 只有手机/暂停面板才两个同时满分（实测 1.00 / 0.97），
    ///        主界面里是半透明（0.2~0.3）；所以它们是"面板"的特征，绝不当"主界面"的证据。
    /// </summary>
    public sealed class NteSelfRescueDetector
    {
        // ===== 1080P ROI（与 Nte_MainInterfaceSelfRescue.json 的 14 项一一对应）=====
        private static readonly Rect RoiHouse = new(266, 16, 60, 57);
        private static readonly Rect RoiBubble = new(19, 986, 65, 58);
        private static readonly Rect RoiBackpack = new(110, 32, 74, 57);
        private static readonly Rect RoiCamera = new(1398, 910, 70, 68);
        private static readonly Rect RoiSettings = new(1517, 910, 75, 68);
        private static readonly Rect RoiConfirm = new(1071, 718, 103, 83);
        private static readonly Rect RoiRemainingEnemy = new(71, 255, 153, 78);
        private static readonly Rect RoiUrbanTycoon = new(102, 26, 141, 73);
        private static readonly Rect RoiClickBlank = new(836, 932, 141, 59);
        private static readonly Rect RoiClose = new(1786, 26, 85, 73);
        private static readonly Rect RoiForbidden = new(1740, 29, 136, 63);
        private static readonly Rect RoiDialogue = new(1740, 29, 136, 63);
        private static readonly Rect RoiSkip = new(1825, 31, 70, 72);
        private static readonly Rect RoiExit = new(42, 16, 73, 66);

        /// <summary>文字类模板（汉化字面）阈值要高一档，避免同位置近似字误命中。</summary>
        public const double TextThreshold = 0.85;

        /// <summary>图标类模板（房子/气泡/相机/螺丝等）阈值。</summary>
        public const double IconThreshold = 0.82;

        /// <summary>手机/暂停面板底栏（相机 + 螺丝）的判定阈值：两者都到这个分才认面板。</summary>
        public const double PanelThreshold = 0.90;

        private static readonly Dictionary<string, string> Labels = new()
        {
            ["Nte_SelfRescue_House"] = "房子",
            ["Nte_SelfRescue_Bubble"] = "气泡",
            ["Nte_Backpack"] = "背包",
            ["Nte_Camera"] = "相机",
            ["Nte_Settings"] = "螺丝",
            ["Nte_Confirm"] = "确定",
            ["Nte_RemainingEnemyCount"] = "剩余敌人",
            ["Nte_UrbanTycoon"] = "都市大亨",
            ["Nte_ClickBlank"] = "点击空白",
            ["Nte_X"] = "关闭",
            ["Nte_SelfRescueForbidden"] = "禁止",
            ["Nte_SelfRescueDialogue"] = "对话",
            ["Nte_SelfRescueSkip"] = "跳过",
            ["Nte_SelfRescueExit"] = "退出",
        };

        public static string LabelOf(string group) => Labels.TryGetValue(group, out var name) ? name : group;

        private readonly NteSelfRescueTemplateService _templates;
        private readonly ILogService _log;

        public NteSelfRescueDetector(NteSelfRescueTemplateService templates, ILogService log)
        {
            _templates = templates;
            _log = log;
        }

        /// <summary>一次全量扫描：把所有模板都过一遍，再按优先级决定场景。</summary>
        /// <param name="verbose">false 时连"证据"那行都不打——过渡期间每秒扫好几次，不能刷屏。</param>
        public SelfRescueObservation Observe(Mat frame, bool verbose = true)
        {
            var hits = new List<SelfRescueHit>();
            var scores = new Dictionary<string, double>();

            // ---- 主界面锚点 ----
            var house = Probe(frame, RoiHouse, "Nte_SelfRescue_House", "房子", IconThreshold, hits, scores);
            var bubble = Probe(frame, RoiBubble, "Nte_SelfRescue_Bubble", "气泡", IconThreshold, hits, scores);

            // ---- 相机/螺丝：不是"主界面证据"，是手机/暂停面板底栏的特征图标 ----
            var camera = Probe(frame, RoiCamera, "Nte_Camera", "相机", IconThreshold, hits, scores);
            var settings = Probe(frame, RoiSettings, "Nte_Settings", "螺丝", IconThreshold, hits, scores);

            // 1) 主界面：以「气泡」为准。
            //    副本内没有气泡（用户实测）；手机/暂停面板打开时气泡被面板压住也扫不到。
            //    房子 实测在主界面是 0.00（只在城镇等场景出现），不再参与判定，只写日志。
            if (bubble.Hit != null)
            {
                return new SelfRescueObservation(SelfRescueScene.MainUi, bubble.Hit, scores, hits);
            }

            // 2) 手机/终端面板：相机 + 螺丝 同时满分是它底栏的确定特征。
            //    主界面也有这两个图标，但常态是半透明（实测 0.2~0.3），不会两个同时 ≥0.90。
            //    命中就按 ESC —— 用户实测「按一次 ESC 就回主界面」。
            if (camera.Score >= PanelThreshold && settings.Score >= PanelThreshold)
            {
                return new SelfRescueObservation(SelfRescueScene.Panel, camera.Hit, scores, hits);
            }

            // 2) 对话槽位：禁止 / 对话 共用同一 ROI（互斥，不会同时出现）；跳过压在禁止右半。
            var forbidden = Probe(frame, RoiForbidden, "Nte_SelfRescueForbidden", "禁止", TextThreshold, hits, scores);
            var dialogue = Probe(frame, RoiDialogue, "Nte_SelfRescueDialogue", "对话", TextThreshold, hits, scores);
            var skip = Probe(frame, RoiSkip, "Nte_SelfRescueSkip", "跳过", TextThreshold, hits, scores);

            var dialogueTarget = PickDialogue(forbidden.Hit, dialogue.Hit, skip.Hit);
            if (dialogueTarget != null)
            {
                return new SelfRescueObservation(SelfRescueScene.Dialogue, dialogueTarget, scores, hits);
            }

            // 3) 弹窗：确定 > 关闭 > 点击空白（后两者只是兜底关闭手段，动作都是点模板中心）。
            var confirm = Probe(frame, RoiConfirm, "Nte_Confirm", "确定", TextThreshold, hits, scores);
            var close = Probe(frame, RoiClose, "Nte_X", "关闭", IconThreshold, hits, scores);
            var clickBlank = Probe(frame, RoiClickBlank, "Nte_ClickBlank", "点击空白", TextThreshold, hits, scores);

            var popupTarget = confirm.Hit ?? close.Hit ?? clickBlank.Hit;
            if (popupTarget != null)
            {
                return new SelfRescueObservation(SelfRescueScene.Popup, popupTarget, scores, hits);
            }

            // 4) 返回类：退出 > 背包 > 都市大亨，动作都是 ESC。
            var exit = Probe(frame, RoiExit, "Nte_SelfRescueExit", "退出", TextThreshold, hits, scores);
            var backpack = Probe(frame, RoiBackpack, "Nte_Backpack", "背包", TextThreshold, hits, scores);
            var urban = Probe(frame, RoiUrbanTycoon, "Nte_UrbanTycoon", "都市大亨", TextThreshold, hits, scores);

            var backTarget = exit.Hit ?? backpack.Hit ?? urban.Hit;
            if (backTarget != null)
            {
                return new SelfRescueObservation(SelfRescueScene.BackUi, backTarget, scores, hits);
            }

            // 5) 战斗：剩余敌人常驻。ESC 打开暂停菜单 → 下一轮扫到"确定"→ 点掉 → 退出副本。
            var enemy = Probe(frame, RoiRemainingEnemy, "Nte_RemainingEnemyCount", "剩余敌人", TextThreshold, hits, scores);
            if (enemy.Hit != null)
            {
                return new SelfRescueObservation(SelfRescueScene.Combat, enemy.Hit, scores, hits);
            }

            // 6) 全不中：Unknown，由调用方决定盲按 ESC 还是放弃。
            if (verbose)
                _log.LogDebug($"[自救][证据] 气泡 {bubble.Score:F2}（唯一判据）/ 房子 {house.Score:F2}（仅城镇出现）/ 相机 {camera.Score:F2} 螺丝 {settings.Score:F2}（面板特征），本轮无可用按钮");
            return new SelfRescueObservation(SelfRescueScene.Unknown, null, scores, hits);
        }

        /// <summary>只问"是不是主界面"，不产生任何动作。</summary>
        public bool IsMainUi(Mat frame) => Observe(frame).IsMainUi;

        /// <summary>禁止与对话同槽互斥，取分高者；跳过单独一个位置，命中就用它。</summary>
        private static SelfRescueHit? PickDialogue(SelfRescueHit? forbidden, SelfRescueHit? dialogue, SelfRescueHit? skip)
        {
            if (skip != null) return skip;
            if (forbidden == null) return dialogue;
            if (dialogue == null) return forbidden;
            return forbidden.Score >= dialogue.Score ? forbidden : dialogue;
        }

        /// <summary>单组匹配。命中则登记到 hits；无论命中与否，分数都写进 scores 供日志排障。</summary>
        private (SelfRescueHit? Hit, double Score) Probe(
            Mat frame, Rect roi, string group, string label, double threshold,
            List<SelfRescueHit> hits, Dictionary<string, double> scores)
        {
            if (!_templates.HasTemplate(group))
            {
                scores[group] = -1;
                return (null, -1);
            }

            var probe = _templates.MatchWithScore(frame, roi, group, threshold);
            scores[group] = probe.Score;

            if (!probe.Matched)
                return (null, probe.Score);

            var hit = new SelfRescueHit(group, label, probe.Score, probe.Hit!.Value);
            hits.Add(hit);
            return (hit, probe.Score);
        }
    }

    /// <summary>自救结束的方式。</summary>
    public enum SelfRescueOutcome
    {
        /// <summary>一开始就在主界面，没动过手。</summary>
        MainUi,
        /// <summary>经过自救回到了主界面。</summary>
        Rescued,
        /// <summary>次数用尽仍失败，且未开启重启。</summary>
        Failed,
        /// <summary>次数用尽，已按设置触发重启游戏（当前任务会随后被守护停掉，重启后从头重跑）。</summary>
        Restarting
    }

    /// <summary>
    /// 自救执行器：ESC 循环。
    /// 每一轮 = 取新帧 → 全量重扫 → 执行首个命中动作 → 等 0.9s（≥ 截图间隔，确保下一帧是动作之后的新帧）→ 再扫。
    /// ESC 最多 5 次；点击/F 不消耗 ESC 次数（它们是在推进流程，不是在硬闯）。
    /// [日志] 每轮 Debug 打完整分数表；动作打 Info；重启把「为什么」的完整过程打出来。
    /// </summary>
    public sealed class NteSelfRescueRunner
    {
        /// <summary>ESC 次数上限。</summary>
        public const int MaxEscAttempts = 5;

        /// <summary>每次动作后等新帧的时间（默认截图间隔 50ms，0.9s 足够刷新）。</summary>
        public const int StepDelayMs = 900;

        /// <summary>动作后等"过渡动画"结束：轮询间隔。</summary>
        private const int SettlePollMs = 200;

        /// <summary>动作后等"过渡动画"结束：最长等待。超时就往下走，绝不挂死。</summary>
        private const int SettleTimeoutMs = 3000;

        /// <summary>这段时间内画面一分都没动 → 判定"这个动作没生效"，提前收工，不白等。</summary>
        private const int SettleNoChangeMs = 1200;

        /// <summary>"画面动过"的判定：任一分差 ≥ 该值。</summary>
        private const double SettleChangeEps = 0.10;

        /// <summary>"画面已稳定"的判定：连续两帧任一分差 ≤ 该值。</summary>
        private const double SettleStableEps = 0.03;

        /// <summary>总轮数兜底，防止 点击↔弹回 死循环。</summary>
        private const int MaxLoops = 24;

        private readonly AutomationService _automation;
        private readonly IInputRouter _router;
        private readonly NteSelfRescueDetector _detector;
        private readonly IConfigService _config;
        private readonly GameSupervisorService _supervisor;
        private readonly ILogService _log;
        private readonly GameForegroundGate _gate;

        public NteSelfRescueRunner(
            AutomationService automation,
            IInputRouter router,
            NteSelfRescueDetector detector,
            IConfigService config,
            GameSupervisorService supervisor,
            ILogService log,
            GameForegroundGate gate)
        {
            _automation = automation;
            _router = router;
            _detector = detector;
            _config = config;
            _supervisor = supervisor;
            _log = log;
            _gate = gate;
        }

        /// <summary>
        /// 把游戏拉回主界面。可安全重复调用：一开始就在主界面会立刻返回 MainUi。
        /// </summary>
        public async Task<SelfRescueOutcome> EnsureMainUiAsync(CancellationToken token = default)
        {
            int escCount = 0;
            bool frameWarned = false;

            // 每一步做了什么，失败/重启时原样吐出来，这就是"为什么重启"的答案
            var trail = new List<string>();
            SelfRescueObservation? last = null;
            int attempt = 0;

            for (int loop = 0; loop < MaxLoops; loop++)
            {
                token.ThrowIfCancellationRequested();

                var hwnd = _automation.CurrentHwnd;
                if (hwnd == IntPtr.Zero)
                {
                    _log.LogError("[自救] 未绑定游戏窗口，无法自救。");
                    return SelfRescueOutcome.Failed;
                }

                // 前台闸门：玩家抢走焦点时原地等，绝不盲按 ESC（否则会跟玩家抢键盘）
                await _gate.WaitAsync(token);

                using var frame = _automation.GetLatestFrame();
                if (frame == null || frame.Empty())
                {
                    if (!frameWarned)
                    {
                        _log.LogWarning("[自救] 暂无可用画面，等待截图引擎出帧…");
                        frameWarned = true;
                    }
                    await Task.Delay(StepDelayMs, token);
                    continue;
                }

                attempt++;
                var obs = _detector.Observe(frame);
                last = obs;

                // 每帧完整分数表——调阈值、认错图全靠这一行
                _log.LogDebug($"[自救][扫描 #{attempt}] 场景={obs.Scene} 阈值(图标{IconThresholdText}/文字{TextThresholdText}) 可见：{obs.DescribeVisible()}");

                if (obs.Scene == SelfRescueScene.MainUi)
                {
                    _log.LogInfo($"[自救] 气泡 {obs.BubbleScore:F2} 命中 = 主界面，已在主界面（第 {attempt} 次扫描，房子 {obs.HouseScore:F2} 仅参考）");
                    if (escCount > 0) _log.LogInfo($"[自救] 自救成功，共按 ESC {escCount} 次。过程：{string.Join(" | ", trail)}");
                    return escCount > 0 ? SelfRescueOutcome.Rescued : SelfRescueOutcome.MainUi;
                }

                bool stop = false;
                string action = "无动作";

                if (obs.Scene == SelfRescueScene.Unknown)
                {
                    if (escCount >= MaxEscAttempts)
                    {
                        stop = true;
                    }
                    else
                    {
                        escCount++;
                        _log.LogWarning($"[自救][{attempt}] 没有可识别按钮，盲按 ESC（{escCount}/{MaxEscAttempts}）。可见：{obs.DescribeVisible()}");
                        _router.KeyPress(hwnd, KeyCode.Esc);
                        action = $"盲按 ESC({escCount}/{MaxEscAttempts})";
                        trail.Add($"#{attempt} 无命中 → ESC({escCount}/{MaxEscAttempts})");
                    }
                }
                else
                {
                    var hit = obs.Target!;
                    switch (obs.Scene)
                    {
                        case SelfRescueScene.Panel:
                            // 手机/终端（暂停）面板：相机 + 螺丝 满分就是它。用户实测 ESC 一次即回主界面。
                            if (escCount >= MaxEscAttempts)
                            {
                                stop = true;
                                break;
                            }
                            escCount++;
                            _log.LogInfo($"[键鼠 {_router.CurrentDrive.ToConfigString()}] 识别到手机/暂停面板（相机{obs.CameraScore:F2} 螺丝{obs.SettingsScore:F2}）→ 按 ESC 关闭（{escCount}/{MaxEscAttempts}）");
                            _router.KeyPress(hwnd, KeyCode.Esc);
                            action = $"关闭面板 ESC({escCount}/{MaxEscAttempts})";
                            trail.Add($"#{attempt} 面板(相机{obs.CameraScore:F2}) → ESC({escCount}/{MaxEscAttempts})");
                            break;

                        case SelfRescueScene.Dialogue:
                            _log.LogInfo($"[键鼠 {_router.CurrentDrive.ToConfigString()}] 找到了 {hit.Label}（{hit.Score:F2}）→ 按 F");
                            _router.KeyPress(hwnd, KeyCode.F);
                            action = $"按 F（{hit.Label}）";
                            trail.Add($"#{attempt} {hit.Label}{hit.Score:F2} → F");
                            break;

                        case SelfRescueScene.Popup:
                            int cx = hit.Box.X + hit.Box.Width / 2;
                            int cy = hit.Box.Y + hit.Box.Height / 2;
                            var (px, py) = _router.ClickLogical(hwnd, cx, cy);
                            _log.LogInfo($"[键鼠 {_router.CurrentDrive.ToConfigString()}] 找到了 {hit.Label}（{hit.Score:F2}）→ 点击模板中心 ({px},{py})");
                            action = $"点击 {hit.Label}({px},{py})";
                            trail.Add($"#{attempt} {hit.Label}{hit.Score:F2} → 点击({px},{py})");
                            break;

                        default: // BackUi / Combat
                            if (escCount >= MaxEscAttempts)
                            {
                                stop = true;
                                break;
                            }
                            escCount++;
                            _log.LogInfo($"[键鼠 {_router.CurrentDrive.ToConfigString()}] 找到了 {hit.Label}（{hit.Score:F2}）→ 按 ESC（{escCount}/{MaxEscAttempts}）");
                            _router.KeyPress(hwnd, KeyCode.Esc);
                            action = $"按 ESC（{hit.Label}）";
                            trail.Add($"#{attempt} {hit.Label}{hit.Score:F2} → ESC({escCount}/{MaxEscAttempts})");
                            break;
                    }
                }

                if (stop) break;

                // 动作后必须等"过渡"走完再判下一轮：ESC 会开/关界面且带淡入淡出，
                // 过渡中间那几帧半透明图标会命中不该命中的模板（旧日志里的 关闭0.88、相机0.30 就是它）。
                await WaitSettledAsync(hwnd, obs, action, token);
            }

            // ===== 失败/重启：把原因讲清楚再决定下一步 =====
            var cfg = _config.Load();
            string reason = $"连续 {escCount}/{MaxEscAttempts} 次 ESC 后仍未命中主界面（判据：气泡）";
            string detail = trail.Count == 0
                ? "（还没有执行过任何动作，可能一直没有可用画面）"
                : string.Join(" | ", trail);

            if (cfg.TaskSelfRescueRestartGame)
            {
                _log.LogWarning($"[自救] 触发重启游戏，原因：{reason}。");
                _log.LogInfo($"[自救] 重启原因·过程：{detail}");
                if (last != null)
                    _log.LogInfo($"[自救] 重启原因·最后画面：场景={last.Scene}（{last.DescribeWhy()}）可见：{last.DescribeVisible()}");
                StartRestart(cfg, reason, detail);
                return SelfRescueOutcome.Restarting;
            }

            _log.LogError($"[自救] 自救失败，原因：{reason}（未开启「任务自救失败时重启游戏」）。");
            _log.LogInfo($"[自救] 失败过程：{detail}");
            if (last != null)
                _log.LogInfo($"[自救] 最后画面：场景={last.Scene}（{last.DescribeWhy()}）可见：{last.DescribeVisible()}");
            return SelfRescueOutcome.Failed;
        }

        private string IconThresholdText => NteSelfRescueDetector.IconThreshold.ToString("F2");
        private string TextThresholdText => NteSelfRescueDetector.TextThreshold.ToString("F2");

        /// <summary>
        /// 动作之后先等"过渡"走完，再判下一轮。
        /// [为什么] ESC 是开/关界面，界面有淡入淡出＋滑入动画；过渡中间那几帧图标是半透明或带残影，
        ///         会命中本不该命中的模板（旧日志里的「关闭0.88」「相机0.30」就是过渡帧）。
        /// [怎么等] 200ms 取一帧比分数表：既要"明显变过"（说明动作生效了），又要"连续两帧几乎不动"（说明动画停了）。
        /// [不阻塞] 全程 await + 3s 上限，绝不 Thread.Sleep、绝不无限等；1.2s 内画面一分都没动就当动作没生效，提前收工。
        /// </summary>
        private async Task WaitSettledAsync(IntPtr hwnd, SelfRescueObservation before, string action, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            SelfRescueObservation? prev = null;
            bool everChanged = false;

            while (sw.ElapsedMilliseconds < SettleTimeoutMs)
            {
                token.ThrowIfCancellationRequested();

                // 过渡期间玩家把游戏切走的话，先等前台，别在别人的窗口上乱点
                await _gate.WaitAsync(token);
                await Task.Delay(SettlePollMs, token).ConfigureAwait(false);

                using var frame = _automation.GetLatestFrame();
                if (frame == null || frame.Empty()) continue;

                var cur = _detector.Observe(frame, verbose: false);
                bool changed = MaxDelta(before, cur) >= SettleChangeEps;
                if (changed) everChanged = true;

                bool stable = prev != null && MaxDelta(prev, cur) <= SettleStableEps;
                if (everChanged && stable)
                {
                    _log.LogDebug($"[自救] {action} → 过渡结束（{sw.ElapsedMilliseconds} ms，场景={cur.Scene}），再判一次");
                    return;
                }

                // 动作像是没生效：不用傻等满 3s
                if (!everChanged && sw.ElapsedMilliseconds >= SettleNoChangeMs)
                {
                    _log.LogWarning($"[自救] {action} → {SettleNoChangeMs} ms 内画面完全没变，判断这个动作没生效，改换手段");
                    return;
                }

                prev = cur;
            }

            _log.LogDebug($"[自救] {action} → {SettleTimeoutMs} ms 仍未稳定，按超时继续（不卡住流程）");
        }

        /// <summary>两份分数表的最大差值（只比较两边都有效的 key）。</summary>
        private static double MaxDelta(SelfRescueObservation a, SelfRescueObservation b)
        {
            double max = 0;
            foreach (var kv in b.Scores)
            {
                if (a.Scores.TryGetValue(kv.Key, out var v) && v >= 0 && kv.Value >= 0)
                    max = Math.Max(max, Math.Abs(kv.Value - v));
            }
            return max;
        }

        /// <summary>
        /// 按设置重启游戏。必须分离到独立任务：
        /// RestartAfterCrashAsync 会 StopAllAsync 停掉所有任务（含调用方），
        /// 若同步 await，它内部的 Delay 会随调用方 token 一起被取消。
        /// </summary>
        private void StartRestart(AppConfig cfg, string reason, string detail)
        {
            _log.LogWarning($"[自救] 重启后任务将从开头重跑。原因：{reason}");

            _ = Task.Run(async () =>
            {
                try
                {
                    string procName = Path.GetFileNameWithoutExtension(GameConstants.GameExe);
                    var proc = Process.GetProcessesByName(procName).FirstOrDefault();
                    if (proc != null)
                    {
                        _log.LogWarning($"[自救] 结束游戏进程 {proc.ProcessName} (PID {proc.Id})，原因：自救失败（{detail}）");
                        proc.Kill(entireProcessTree: true);
                        try { await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
                        catch { /* 超时/已退出都继续走重启 */ }
                    }
                    else
                    {
                        _log.LogWarning($"[自救] 未找到 {procName} 进程，直接走启动流程。");
                    }

                    await Task.Delay(1500);
                    _log.LogInfo("[自救] 交给监管器重启…");
                    await _supervisor.RestartAfterCrashAsync(cfg, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _log.LogError($"[自救] 重启游戏失败: {ex.Message}");
                }
            });
        }
    }
}
