using System.Collections.Generic;
using TrustSP.Models.Toolkit;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Toolkit
{
    /// <summary>
    /// 工具箱注册表：只保留开发者工具与 DPS 统计。
    /// </summary>
    public class ToolkitService : IToolkitService
    {
        private readonly DevToolsWindowService _devTools;

        private readonly List<ToolkitToolDescriptor> _tools = new()
        {
            new() { Key="devtools", DisplayName="开发者工具", IconName="Bug24", IsEnabled=true, Kind=ToolkitToolKind.DevTools },
            new() { Key="dps", DisplayName="DPS 统计", IconName="ChartMultiple24", IsEnabled=true, Kind=ToolkitToolKind.Placeholder },
        };

        private readonly IDpsWindowService _dpsWindows;

        public ToolkitService(DevToolsWindowService devTools, IDpsWindowService dpsWindows)
        {
            _devTools = devTools;
            _dpsWindows = dpsWindows;
        }

        public IReadOnlyList<ToolkitToolDescriptor> GetTools() => _tools;

        public void Activate(ToolkitToolDescriptor tool)
        {
            if (tool == null || !tool.IsEnabled) return;
            switch (tool.Kind)
            {
                case ToolkitToolKind.DevTools:
                    _devTools.ShowDevTools();
                    break;
                case ToolkitToolKind.Placeholder when tool.Key == "dps":
                    _dpsWindows.ShowDpsAnalyzer();
                    break;
            }
        }
    }
}
