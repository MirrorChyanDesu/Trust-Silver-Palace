using System;
using TrustSP.Services.Interfaces;
using TrustSP.Helpers;

namespace TrustSP.Services.Activities.CoffeeWorkshop
{
    /// <summary>
    /// 咖啡工坊唯一输入出口。所有点击都经这里，便于 dry-run 开关统一拦截。
    /// 严格走项目统一输入路由 IInputRouter.ClickLogical(hwnd, 1080P逻辑坐标)：
    ///   驱动（物理/后台/Trick）由 InputRouter 按项目 UI 里用户选择的鼠标驱动决定，此处绝不指定、绝不绕过。
    ///   roi.json 坐标即 1080P 逻辑坐标，由 ClickLogical 内部归一化到当前视口。
    /// </summary>
    public class WorkshopInputService
    {
        private readonly IInputRouter _router;
        private readonly IAutomationContext _ctx;

        /// <summary>true=空跑，只记日志不真的点鼠标（状态机 dry-run 用）。</summary>
        public bool DryRun { get; set; }

        public WorkshopInputService(IInputRouter router, IAutomationContext ctx)
        {
            _router = router;
            _ctx = ctx;
        }

        /// <summary>点击 1080P 逻辑坐标。返回是否真的点击（dry-run 返回 false）。</summary>
        public bool ClickLogical(int logicalX, int logicalY, Action<(int Px, int Py)>? onClicked = null)
        {
            var hwnd = _ctx.CurrentHwnd;
            if (hwnd == IntPtr.Zero) return false;

            if (DryRun) return false; // 空跑：不碰输入引擎

            var (px, py) = _router.ClickLogical(hwnd, logicalX, logicalY);
            onClicked?.Invoke((px, py));
            return true;
        }

        /// <summary>点击矩形中心。rect=[x1,y1,x2,y2]（1080P 逻辑坐标）。</summary>
        public bool ClickCenter(int[] rect, Action<(int Px, int Py)>? onClicked = null)
        {
            if (rect == null || rect.Length < 4) return false;
            return ClickLogical((rect[0] + rect[2]) / 2, (rect[1] + rect[3]) / 2, onClicked);
        }

        /// <summary>按空格键（实测：咖啡工坊"下一步"=空格，比点 NextButton 稳）。走统一输入路由，dry-run 不碰键盘。</summary>
        public bool PressSpace(Action? onPressed = null)
        {
            var hwnd = _ctx.CurrentHwnd;
            if (hwnd == IntPtr.Zero) return false;
            if (DryRun) return false;
            _router.KeyPress(hwnd, (int)KeyCode.Space, 50);
            onPressed?.Invoke();
            return true;
        }

        // ── 控火/打发：长按空格（游标上升），到位松开 ──
        private bool _spaceHeld;

        /// <summary>空格是否处于按下状态（供兜底与日志）。</summary>
        public bool IsSpaceHeld => _spaceHeld;

        /// <summary>按下空格并保持（不松手）。重复调用幂等；走统一输入路由 KeyDown，dry-run 不碰键盘但翻状态位。</summary>
        public bool SpaceDown(Action? onDown = null)
        {
            var hwnd = _ctx.CurrentHwnd;
            if (hwnd == IntPtr.Zero) return false;
            if (_spaceHeld) { onDown?.Invoke(); return true; } // 幂等：已经按住就不重复发 KeyDown
            _spaceHeld = true;
            if (!DryRun) _router.KeyDown(hwnd, (int)KeyCode.Space);
            onDown?.Invoke();
            return true;
        }

        /// <summary>松开空格（与 SpaceDown 配对）。未按下时幂等；dry-run 也清状态位，防卡键。</summary>
        public bool SpaceUp(Action? onUp = null)
        {
            if (!_spaceHeld) return false;
            _spaceHeld = false;
            var hwnd = _ctx.CurrentHwnd;
            if (!DryRun && hwnd != IntPtr.Zero) _router.KeyUp(hwnd, (int)KeyCode.Space);
            onUp?.Invoke();
            return true;
        }

        /// <summary>强制松开（异常/重置路径调用），不触发回调。</summary>
        public void ForceSpaceUp()
        {
            if (_spaceHeld) SpaceUp(null);
        }
    }
}
