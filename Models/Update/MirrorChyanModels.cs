using System.Text.Json.Serialization;

namespace TrustSP.Models.Update
{
    /// <summary>Mirror酱 /latest 接口响应外层</summary>
    public class MirrorChyanResponse
    {
        [JsonPropertyName("code")] public int Code { get; set; }
        [JsonPropertyName("msg")] public string Msg { get; set; } = string.Empty;
        [JsonPropertyName("data")] public MirrorChyanData? Data { get; set; }
    }

    /// <summary>Mirror酱 响应 data 节点</summary>
    public class MirrorChyanData
    {
        [JsonPropertyName("version_name")] public string? VersionName { get; set; }
        [JsonPropertyName("release_note")] public string? ReleaseNote { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("filesize")] public long FileSize { get; set; }
        [JsonPropertyName("update_type")] public string? UpdateType { get; set; }
        [JsonPropertyName("channel")] public string? Channel { get; set; }
        [JsonPropertyName("os")] public string? Os { get; set; }
        [JsonPropertyName("arch")] public string? Arch { get; set; }
        [JsonPropertyName("custom_data")] public string? CustomData { get; set; }
        [JsonPropertyName("cdk_expired_time")] public long CdkExpiredTime { get; set; }
    }
}
