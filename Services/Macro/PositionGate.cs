using System.Linq;
using TrustSP.Models.Macro;
using TrustSP.Models.Position;
using TrustSP.Services.Interfaces;
namespace TrustSP.Services.Macro
{
    public enum GateVerdict { Allowed, Skipped, Rejected }
    public sealed record GateResult(GateVerdict Verdict, string Message)
    {
        /// <summary>只有 Rejected 才拦截；Skipped 表示"没校验但放行"。</summary>
        public bool Allowed => Verdict != GateVerdict.Rejected;
    }
    /// <summary>回放位置门控（纯逻辑，无副作用，便于单测）。</summary>
    public static class PositionGate
    {
        public static GateResult CheckStart(MacroFile macro, IPositionService? position)
        {
            var info = macro.Info;
            var mode = info?.PositionGate ?? PositionGateMode.Off;
            if (mode == PositionGateMode.Off)
                return new(GateVerdict.Skipped, "位置门控已关闭");
            var anchor = macro.MacroEvents?.FirstOrDefault(e => e?.Position != null)?.Position;
            if (anchor == null)
                return new(GateVerdict.Skipped, "该宏未录制坐标，跳过位置校验");
            if (position is not { IsRunning: true })
                return new(GateVerdict.Skipped, "抓包未运行，取不到当前位置，已放行（开启抓包可启用位置校验）");
            var now = position.Latest;
            if (now == null)
                return new(GateVerdict.Skipped, "尚未取得定位，已放行");
            double radius = info?.PositionGateRadiusCm ?? 300;
            double d = PositionSnapshot.From(now)!.Distance2DTo(anchor);
            if (d > radius)
                return new(GateVerdict.Rejected,
                    $"当前位置与录制起点偏差 {d:F0}cm，超过容差 {radius:F0}cm，已拒绝回放");
            return new(GateVerdict.Allowed, $"起点校验通过（偏差 {d:F0}cm / 容差 {radius:F0}cm）");
        }
        public static double DistanceCm(PositionSample now, PositionSnapshot recorded)
            => PositionSnapshot.From(now)!.Distance2DTo(recorded);
    }
}
