using System;

namespace TrustSP.Services.Interfaces
{
    public interface ILogService
    {
        event Action<string>? OnLogReceived;
        bool IsEnabled { get; set; }

        /// <summary>开发者模式总闸：true 时 LogDebug 进入管线并推送 UI。启动时按配置初始化。</summary>
        bool VerboseEnabled { get; set; }
        bool TraceEnabled { get; set; }

        void Log(string message);
        void LogDebug(string message);
        void LogInfo(string message);
        void LogWarning(string message);
        void LogError(string message);
        void LogTrace(string message);

        /// <summary>截图诊断通道（级别 CAPTURE）：截图引擎、抓帧心跳、截图失败/自愈等与截图相关的日志，独立于 INFO/DEBUG/TRACE。</summary>
        void LogCapture(string message);

        /// <summary>
        /// 清空产出的日志文件：丢弃尚未落盘的队列并删除 Logs 目录里全部 Log_*.txt，返回删除的文件数。
        /// 之后的日志会从新建的空文件继续写，不影响当前运行和日志窗口已显示的内容。
        /// </summary>
        int ClearLogFiles();
    }
}
