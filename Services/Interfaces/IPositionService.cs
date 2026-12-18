using System;
using TrustSP.Models.Position;


namespace TrustSP.Services.Interfaces
{
    /// <summary>
    /// 抓包定位服务契约（DI 单例，全局唯一抓包会话）。
    /// 链路：独立 UDP 抓包 → 自动探测 prefix/端口 → field87 位宽解码
    /// → 世界坐标换算地图像素 → 发布 PositionChanged。
    /// 其他模块需要定位时，构造注入本接口即可，无需引用任何抓包/解码实现。
    /// 注意：
    /// 1. 本接口故意不含 IDisposable —— 单例生命周期归 DI 容器，业务方只允许 Start/Stop；
    /// 2. Start/Stop 需在同一线程（UI 线程）调用，非并发安全；
    /// 3. 事件由抓包回调线程触发，订阅方操作 UI 必须自行切换到 UI 线程。
    /// </summary>
    public interface IPositionService
    {
        /// <summary>坐标更新。由抓包回调线程触发 —— 订阅方操作 UI 必须自行切换到 UI 线程。</summary>
        event Action<PositionSample>? PositionChanged;

        /// <summary>状态文本变化（启动/锁定/停止）。可能来自后台线程。</summary>
        event Action<string>? StatusChanged;

        /// <summary>抓包是否运行中。</summary>
        bool IsRunning { get; }

        /// <summary>本次会话已解码帧数。</summary>
        int FrameCount { get; }

        /// <summary>最近一条定位样本；尚未定位时为 null。</summary>
        PositionSample? Latest { get; }

        /// <summary>当前抓包网卡名；未启动时为 null。</summary>
        string? DeviceName { get; }

        /// <summary>当前协议画像文本（prefix/port/field），探测中为提示文本。</summary>
        string ProfileText { get; }

        /// <summary>
        /// 启动抓包（幂等：运行中重复调用无效果）。
        /// 无可用网卡 / Npcap 未安装等情况会抛出异常（内部状态已回滚），调用方需捕获并提示用户。
        /// </summary>
        void Start();

        /// <summary>停止抓包（幂等：未运行时调用无效果）。</summary>
        void Stop();

        /// <summary>获取抓包租约（所有者制引用计数，详见实现）。首个租约物理启动，后续只计数。</summary>
        void Acquire(string owner);

        /// <summary>释放租约；最后一个租约释放时物理停止抓包。未知/重复 owner 安全忽略。</summary>
        void Release(string owner);
    }
}
