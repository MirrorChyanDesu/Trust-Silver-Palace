using System;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Activities
{
    /// <summary>
    /// 未开发活动的占位 Service：实现同一 IActivityAutomation 接口，
    /// Start 只发一条"开发中"日志并保持 Idle，为以后插件化留位。
    /// </summary>
    public class PlaceholderActivityService : IActivityAutomation
    {
        public string ActivityKey { get; }
        private readonly string _displayName;
        private readonly ILogService _log;
        private ActivityStatus _status = ActivityStatus.Idle;

        public ActivityStatus Status => _status;
        public event Action<ActivityStatus, string>? StatusChanged;

        public PlaceholderActivityService(string key, string displayName, ILogService log)
        {
            ActivityKey = key;
            _displayName = displayName;
            _log = log;
        }

        public Task StartAsync(CancellationToken ct)
        {
            string msg = $"{_displayName} 正在加班制作中（功能开发中）";
            _log.LogInfo($"[{_displayName}] " + msg);
            StatusChanged?.Invoke(ActivityStatus.Idle, msg);
            return Task.CompletedTask;
        }

        public void Stop()
        {
            StatusChanged?.Invoke(ActivityStatus.Idle, "已停止");
        }
    }
}
