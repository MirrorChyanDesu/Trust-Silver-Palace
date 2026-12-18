using Gma.System.MouseKeyHook;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms; // 需要 UseWindowsForms=true
using TrustSP.Helpers;
using TrustSP.Models.Macro;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Macro
{
    public interface IMacroSession : IDisposable
    {
        long CurrentDuration { get; }
        int EventCount { get; }
        MacroFile GetMergedMacro(MacroInfo info);
    }

    public class MacroSession : IMacroSession
    {
        private readonly IKeyboardMouseEvents _hook;
        private readonly Stopwatch _stopwatch = new();
        private readonly List<MacroEvent> _rawEvents = new();
        private readonly IntPtr _targetHwnd;
        private readonly HashSet<int> _pressedKeys = new();
        private readonly HashSet<string> _pressedMouseButtons = new();
        private readonly int _targetProcessId = Environment.ProcessId;
        private readonly IPositionService? _positionService;
        private readonly HashSet<int> _suppressedKeys = new();   // 新增：录制开始/停止热键的当前绑定键值（VK）
        // ── raw 增量通道：用 WM_INPUT 记录手甩增量，不受光标钉边影响 ──
        private RawMouseRecorder? _raw;
        private volatile bool _rawEverReceived;  // raw 通道是否收到过增量（注册失败/无数据时的降级保底信号）
        // ── 场景判断：每 50ms 识别画面，命中 Nte_Bubble/Nte_House 任一 = 主界面 ──
        // 主界面 → 只记相对增量（MouseMoveBy），绝对坐标让位；UI 面板 → 只记绝对坐标，增量让位。
        private readonly IGameService? _gameService;
        private readonly NteRenderContextManager? _renderContext;
        private readonly NteMacroTemplateService? _macroTemplates;
        private System.Threading.Timer? _sceneProbeTimer;
        private volatile bool _isInMainUi;       // 默认 false（UI 面板）：首帧未识别时走绝对坐标保底
        private static readonly Rect BubbleRoi = new(22, 990, 49, 41);   // Nte_Bubble 搜索区
        private static readonly Rect HouseRoi = new(263, 19, 69, 52);    // Nte_House 搜索区
        private const int SceneProbeIntervalMs = 50;
        private readonly object _sync = new(); // 事件列表现在会被钩子线程和 WM_INPUT 线程同时写
        private long _lastSampleMs = long.MinValue / 2;
        private const int MoveSampleIntervalMs = 100;
        // ── 鼠标移动抽稀：钩子 250–500Hz 全量上报，60Hz 以内的移动没有回放价值 ──
        private const long MoveRecordMinIntervalMs = 16;   // 记录间隔下限（≈60Hz，与游戏帧率对齐）
        private long _lastMoveRecordMs = long.MinValue / 2;

        public long CurrentDuration => _stopwatch.ElapsedMilliseconds;
        public int EventCount => _rawEvents.Count;

        public MacroSession(IntPtr targetHwnd, IPositionService? positionService = null,
            IReadOnlyCollection<int>? suppressedKeys = null,
            IGameService? gameService = null,
            NteRenderContextManager? renderContext = null,
            NteMacroTemplateService? macroTemplates = null)
        {
            _targetHwnd = targetHwnd;
            _positionService = positionService;
            if (suppressedKeys is not null)
                foreach (var vk in suppressedKeys)
                    _suppressedKeys.Add(vk);
            _hook = Hook.GlobalEvents();
            _hook.KeyDown += OnKeyDown;
            _hook.KeyUp += OnKeyUp;
            _hook.MouseDown += OnMouseDown;
            _hook.MouseUp += OnMouseUp;
            _hook.MouseMove += OnMouseMove;
            _hook.MouseWheel += OnMouseWheel;
            _stopwatch.Restart();
            _raw = new RawMouseRecorder();
            _raw.Delta += OnRawDelta;

            // 场景判断：依赖齐全才启动；取不到依赖时 _isInMainUi 恒 false → 全程绝对坐标（与旧行为一致）
            _gameService = gameService;
            _renderContext = renderContext;
            _macroTemplates = macroTemplates;
            if (_gameService is not null && _renderContext is not null && _macroTemplates is not null)
            {
                _sceneProbeTimer = new System.Threading.Timer(ProbeScene, null, 0, SceneProbeIntervalMs);
            }
        }

        /// <summary>
        /// 每 50ms 取一帧（GameService 有兜底单发截图，始终有帧）→ 归一化到 1080P →
        /// 在两个固定 ROI 内匹配模板。Nte_Bubble / Nte_House 任一命中 = 主界面。
        /// 在线程池回调执行，不改 UI；匹配服务的 _memoKey 记忆仅 MatchAnyAcrossAllGroups 用，此处 MatchAny 只读。
        /// </summary>
        private void ProbeScene(object? state)
        {
            if (_gameService is null || _renderContext is null || _macroTemplates is null) return;
            Mat? frame = null;
            Mat? norm = null;
            try
            {
                (frame, _) = _gameService.GetLatestFrameWithTimestamp();   // 返回 Clone 副本，用完需 Dispose
                if (frame is null || frame.Empty()) return;
                norm = _renderContext.SyncNteRenderFrame(frame);          // 返回新 Mat（Clone/Resize），用完需 Dispose
                bool bubble = _macroTemplates.MatchAny(norm, BubbleRoi, "Nte_Bubble") is not null;
                bool house = !bubble && _macroTemplates.MatchAny(norm, HouseRoi, "Nte_House") is not null;
                _isInMainUi = bubble || house;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[宏录制] 场景识别异常: {ex.Message}");
            }
            finally
            {
                norm?.Dispose();
                frame?.Dispose();
            }
        }

        private bool IsSelfForeground() 
        {
            IntPtr fore = NativeMethods.GetForegroundWindow();
            NativeMethods.GetWindowThreadProcessId(fore, out uint pid);
            return pid == _targetProcessId;
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (IsSelfForeground() || _pressedKeys.Contains(e.KeyValue)) return;
            if (_suppressedKeys.Contains(e.KeyValue)) return;   // 开始/停止录制热键自身：不录
            _pressedKeys.Add(e.KeyValue);
            Record(MacroEventType.KeyDown, keyCode: e.KeyValue);
        }

        private void OnKeyUp(object? sender, KeyEventArgs e)
        {
            if (IsSelfForeground()) return;
            if (_suppressedKeys.Contains(e.KeyValue)) return;   // 显式丢弃（孤儿判断也能兜住，这里声明意图）
            // 孤儿 KeyUp：本次录制内没有对应 KeyDown（按下发生在录制开始之前），
            // 典型 = 开始热键自身的松开。丢弃，避免回放时发出孤立的 key-up。
            if (!_pressedKeys.Remove(e.KeyValue)) return;
            Record(MacroEventType.KeyUp, keyCode: e.KeyValue);
        }

        private void OnMouseDown(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            string btn = e.Button.ToString();
            if (_pressedMouseButtons.Contains(btn)) return;
            _pressedMouseButtons.Add(btn);

            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseDown, mx: pt.X, my: pt.Y, button: btn);
        }

        private void OnMouseUp(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            string btn = e.Button.ToString();
            if (!_pressedMouseButtons.Remove(btn)) return;   // 孤儿 MouseUp 同理
            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseUp, mx: pt.X, my: pt.Y, button: btn);
        }

        private void OnMouseMove(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            // 双通道互斥：主界面（鼠标锁定转视角）且 raw 增量确实在到达 → 绝对坐标让位；
            // UI 面板（_isInMainUi=false）→ 绝对坐标照记，用于点按钮精确落位。
            // 降级：raw 从未收到过增量（注册失败/无数据）时 _rawEverReceived=false → 绝对坐标不掐断，保证不比旧行为差。
            if (_isInMainUi && _rawEverReceived) return;
            long now = _stopwatch.ElapsedMilliseconds;
            if (now - _lastMoveRecordMs < MoveRecordMinIntervalMs) return;
            _lastMoveRecordMs = now;
            var pt = new Win32Input.POINT { X = e.X, Y = e.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseMoveTo, mx: pt.X, my: pt.Y);
        }

        private void OnRawDelta(int dx, int dy)
        {
            if (IsSelfForeground()) return; // 与钩子通道同规则：仅自己前台不录
            // 场景互斥：只在主界面记相对增量；UI 面板下 raw 增量丢弃，避免"绝对跳 + 相对移"打架、点按钮失准。
            // 场景依赖缺失（_isInMainUi 恒 false）时也丢弃增量 → 全程绝对坐标，与未改前一致。
            if (!_isInMainUi) return;
            _rawEverReceived = true;         // 标记 raw 通道确实在到达 → OnMouseMove 可安全让位
            lock (_sync)
                _rawEvents.Add(new MacroEvent
                {
                    Type = MacroEventType.MouseMoveBy,
                    Time = _stopwatch.ElapsedMilliseconds,
                    MouseX = dx, MouseY = dy   // MoveBy 的 X/Y 语义 = 相对增量
                });
        }

        private void OnMouseWheel(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            Record(MacroEventType.MouseWheel, my: e.Delta);
        }

        private void Record(MacroEventType type, int? keyCode = null, int? mx = null, int? my = null, string? button = null)
        {
            lock (_sync)
                _rawEvents.Add(new MacroEvent
                {
                    Type = type,
                    Time = _stopwatch.ElapsedMilliseconds,
                    KeyCode = keyCode,
                    MouseX = mx,
                    MouseY = my,
                    MouseButton = button,
                    Position = CapturePosition(type)
                });
        }

        /// <summary>
        /// 取当前坐标快照。抓包未运行 / 尚无定位 → null（回放时跳过校验）。
        /// 鼠标移动事件量大（100Hz+），按 100ms 节流避免宏文件膨胀；
        /// 键盘/点击/滚轮数量少且是"动作发生点"，必挂。
        /// </summary>
        private PositionSnapshot? CapturePosition(MacroEventType type)
        {
            if (_positionService is not { IsRunning: true }) return null;
            var latest = _positionService.Latest;   // 不可变 record，跨线程读安全
            if (latest == null) return null;
            long now = _stopwatch.ElapsedMilliseconds;
            if (type == MacroEventType.MouseMoveTo && now - _lastSampleMs < MoveSampleIntervalMs)
                return null;
            _lastSampleMs = now;
            return PositionSnapshot.From(latest);
        }

        public MacroFile GetMergedMacro(MacroInfo info)
        {
            lock (_sync)
            {
                CleanupTail();
                var result = new MacroFile { Info = info, SchemaVersion = 1 };
                result.MacroEvents = _rawEvents;
                return result;
            }
        }

        /// <summary>
        /// 保存前清理事件尾部（幂等，可重复调用）：
        /// 1) 丢弃末尾"按下后直到停止也未松开"的 KeyDown——典型 = 停止热键的 KeyDown
        ///    （按下的瞬间触发了停止录制，松开发生在录制结束之后，永远等不到配对的 KeyUp）；
        /// 2) 为其余仍按住的键/鼠标键补合成 KeyUp/MouseUp（如按住 Alt 拖视角直到停止），
        ///    使宏自包含，不再依赖回放端 finally 的 ReleaseAllKeys 兜底。
        /// </summary>
        private void CleanupTail()
        {
            while (_rawEvents.Count > 0)
            {
                var last = _rawEvents[^1];
                if (last.Type == MacroEventType.KeyDown && last.KeyCode is int kc && _pressedKeys.Contains(kc))
                {
                    _pressedKeys.Remove(kc);
                    _rawEvents.RemoveAt(_rawEvents.Count - 1);
                }
                else break;
            }
            foreach (var kc in _pressedKeys)
                _rawEvents.Add(new MacroEvent { Type = MacroEventType.KeyUp, Time = _stopwatch.ElapsedMilliseconds, KeyCode = kc });
            _pressedKeys.Clear();
            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            foreach (var btn in _pressedMouseButtons)
                _rawEvents.Add(new MacroEvent { Type = MacroEventType.MouseUp, Time = _stopwatch.ElapsedMilliseconds, MouseX = pt.X, MouseY = pt.Y, MouseButton = btn });
            _pressedMouseButtons.Clear();
        }

        public void Dispose()
        {
            _stopwatch.Stop();
            _sceneProbeTimer?.Dispose();   // 先停场景探测，避免与事件写入竞态
            _sceneProbeTimer = null;
            _hook.KeyDown -= OnKeyDown;
            _hook.KeyUp -= OnKeyUp;
            _hook.MouseDown -= OnMouseDown;
            _hook.MouseUp -= OnMouseUp;
            _hook.MouseMove -= OnMouseMove;
            _hook.MouseWheel -= OnMouseWheel;
            _hook.Dispose();
            _raw?.Dispose();
        }
    }
}