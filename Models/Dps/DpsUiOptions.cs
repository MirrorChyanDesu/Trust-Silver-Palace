using System.Text.Json.Serialization;

namespace TrustSP.Models.Dps;

/// <summary>
/// DPS 窗口的 UI 选项（持久化到 UserData/dps_ui.json）。
/// 中文值即 i18n key，与项目翻译约定一致。
/// </summary>
public sealed class DpsUiOptions
{
    /// <summary>显示单位："万" 或 "K/M/G"。</summary>
    public string Unit { get; set; } = "万";

    /// <summary>窗口透明度 0.2 ~ 1.0。</summary>
    public double Opacity { get; set; } = 1.0;

    /// <summary>脱战重置："不重置" / "5秒" / "10秒" / "30秒"。</summary>
    public string ResetMode { get; set; } = "5秒";

    /// <summary>历史记录保存方式："每次战斗后保存" / "手动保存" / "不保存"。</summary>
    public string HistoryMode { get; set; } = "每次战斗后保存";

    /// <summary>上次选择的网卡名（用于下次自动选中）。</summary>
    public string? RememberedDeviceName { get; set; }

    /// <summary>是否已同意风险告知。</summary>
    public bool RiskAgreed { get; set; }

    [JsonIgnore]
    public bool IsWanUnit => Unit == "万";
}
