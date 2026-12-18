using System.Collections.Generic;

namespace TrustSP.Models
{
    /// <summary>调度器配置组持久化模型：UserData\Scheduler\{组名}.json，schema v1。</summary>
    public sealed class SchedulerGroupDoc
    {
        public int Schema { get; set; } = 1;
        public string Name { get; set; } = "";
        public List<SchedulerTaskItem> Tasks { get; set; } = new();
    }

    public sealed class SchedulerTaskItem
    {
        public string Name { get; set; } = "";
        /// <summary>
        /// JsScript = Target 为 UserData\Scripts 下脚本文件名；
        /// Shell = Target 为完整 cmd 命令行；
        /// KeyMouse = Target 为 Data\Macros 下宏文件名（只接受文件名，不接受路径）。
        /// </summary>
        public string Type { get; set; } = "JsScript";
        /// <summary>含义随 Type 变化（见 Type 注释）。</summary>
        public string Target { get; set; } = "";
        public int RunNum { get; set; } = 1;
        public bool Enabled { get; set; } = true;
        /// <summary>单次执行超时（秒）。0 = 不限时，靠手动停止。</summary>
        public int TimeoutSeconds { get; set; } = 0;

        /// <summary>失败后的额外重试次数。0 = 不重试。与 RunNum 的“重复执行 N 遍”语义无关。</summary>
        public int RetryCount { get; set; } = 0;

        /// <summary>失败重试的间隔（毫秒）。</summary>
        public int RetryDelayMs { get; set; } = 1000;
    }
}
