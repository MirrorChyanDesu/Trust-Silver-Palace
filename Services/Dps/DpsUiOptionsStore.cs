using System.IO;
using System.Text.Json;
using TrustSP.Models.Dps;

namespace TrustSP.Services.Dps;

/// <summary>
/// DpsUiOptions 的读写（UserData/dps_ui.json）。
/// 读写失败一律回退默认值，不阻塞 UI。
/// </summary>
public sealed class DpsUiOptionsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _path;

    public DpsUiOptions Options { get; private set; } = new();

    public DpsUiOptionsStore()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "UserData");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "dps_ui.json");
        Load();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(Options, JsonOpts));
        }
        catch
        {
            // 配置写入失败不阻塞功能，下次保存重试
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var loaded = JsonSerializer.Deserialize<DpsUiOptions>(File.ReadAllText(_path));
            if (loaded != null) Options = loaded;
        }
        catch
        {
            // 文件损坏时回退默认值
        }
    }
}
