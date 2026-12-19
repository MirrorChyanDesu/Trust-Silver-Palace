using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TrustSP.Helpers;
using TrustSP.Services.Interfaces;

namespace TrustSP.Services.Game
{
    /// <summary>
    /// 免启动器直启（复现官方启动器与游戏本体之间的本地握手）。
    ///
    /// 【为什么要这套握手】
    /// 游戏本体启动后会执行 LuaApp.DetectWindowsLauncher → VerifyLaunchToken，
    /// 校验不通过就自行 ExitGame（退出码 0）。官方启动器的做法是：
    ///   1. 建一个名为 SilverPalace_&lt;32位hex&gt; 的共享内存（0x800 字节），
    ///      把 JSON 载荷做 AES-192-CBC + PKCS7 加密再 base64 写入；
    ///   2. 把「共享内存名」用同一密钥加密 + base64，作为 -Key= 参数传给游戏：
    ///      "SilverPalaceClient-Win64-Shipping.exe" SilverPalace -Key=&lt;base64(AES(名字))&gt;；
    ///   3. 保持共享内存句柄直到游戏读完（这里保持到进程退出，与参考实现一致）。
    /// JSON 里真正被校验的是 Ticket：必须正好 5 段 '|'，第 5 段等于内置的固定串。
    ///
    /// 【它的边界】
    /// 只绕过「启动器窗口 → 启动器更新 → 点进入游戏」这一段；
    /// 游戏本体自带的资源热更（加载界面「正在检查资源完整性」）照常进行。
    /// 基础包大版本更新只有官方启动器会做，所以直启失败/提前退出时由调用方回退到启动器流程。
    /// </summary>
    public class DirectLaunchService
    {
        private const int SectionSize = 0x800;
        private const int MaxJsonBytes = 1535;               // 1535 字节 → PKCS7 补到 1536 → base64 正好 2048 字符
        private const string KeyB64 = "dnMwVTlKbzFJejNUcEVmblRPUkhtN0Vo";
        private const string IvB64 = "MWFPUkZnNXRDMkFUNU1CTQ==";
        private const string TicketTail = KeyB64;            // 游戏最终校验：第 5 段必须等于这个固定串
        private const int WindowWaitTimeoutMs = 30_000;      // 30 秒内拿不到游戏窗口就判失败
        private const int MaxSectionAttempts = 16;

        private static readonly byte[] Key = Convert.FromBase64String(KeyB64);   // 24 字节 → AES-192
        private static readonly byte[] Iv = Convert.FromBase64String(IvB64);     // 16 字节

        private readonly WindowFinder _windowFinder = new();

        public sealed class LaunchResult
        {
            public bool Success { get; init; }
            public IntPtr Hwnd { get; init; }
            public string Reason { get; init; } = string.Empty;
            public static LaunchResult Ok(IntPtr hwnd) => new() { Success = true, Hwnd = hwnd };
            public static LaunchResult Fail(string reason) => new() { Success = false, Reason = reason };
        }

        /// <summary>
        /// 推导/解析游戏本体（Shipping.exe）路径：
        ///   ① 玩家手动填过且文件存在（只在自动推导失败的极端情况下才会填）→ 直接用；
        ///   ② 否则从启动器 exe 所在目录逐级向上（最多 4 层）找固定目录结构：
        ///      · &lt;安装根&gt;\Silver Palace\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe
        ///      · 或目录本身就是游戏根：&lt;游戏根&gt;\SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe
        /// 这样玩家只需要填启动器路径，不用维护两个路径。
        /// </summary>
        public static bool TryResolveShippingExe(string? launcherPath, string? manualGameExePath, out string shippingExe, out string reason)
        {
            shippingExe = string.Empty;
            reason = string.Empty;

            // ① 手动指定的本体路径：名称必须是 Shipping.exe，避免误选到别的东西
            if (!string.IsNullOrWhiteSpace(manualGameExePath) && File.Exists(manualGameExePath))
            {
                if (string.Equals(Path.GetFileName(manualGameExePath), GameConstants.GameExe, StringComparison.OrdinalIgnoreCase))
                {
                    shippingExe = Path.GetFullPath(manualGameExePath);
                    return true;
                }
                reason = $"手动指定的游戏本体不是 {GameConstants.GameExe}：" + manualGameExePath;
                return false;
            }
            if (!string.IsNullOrWhiteSpace(manualGameExePath))
                reason = "手动指定的游戏本体路径已失效：" + manualGameExePath;
            else
                reason = "未指定游戏本体路径";

            if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
            {
                reason += "；同时没有有效的启动器路径，无法从它推导游戏本体";
                return false;
            }

            var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(launcherPath))!);
            for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
            {
                string c1 = Path.Combine(dir.FullName, "Silver Palace", "SilverPalace", "Binaries", "Win64", GameConstants.GameExe);
                if (File.Exists(c1)) { shippingExe = c1; return true; }

                string c2 = Path.Combine(dir.FullName, "SilverPalace", "Binaries", "Win64", GameConstants.GameExe);
                if (File.Exists(c2)) { shippingExe = c2; return true; }
            }

            reason = "在启动器目录附近没找到游戏本体（Silver Palace\\SilverPalace\\Binaries\\Win64\\" + GameConstants.GameExe + "）";
            return false;
        }

        /// <summary>
        /// 执行一次直启：建共享内存握手 → 拉起 Shipping.exe → 等游戏窗口。
        /// 失败时返回的原因写进日志并由调用方决定是否回退启动器流程；
        /// 超过 30 秒仍无窗口会结束这个卡住的游戏进程，避免回退启动器后出现双开冲突。
        /// </summary>
        public async Task<LaunchResult> LaunchAsync(string? launcherPath, string? manualGameExePath, ILogService log, CancellationToken token)
        {
            if (!TryResolveShippingExe(launcherPath, manualGameExePath, out string shippingExe, out string why))
            {
                log.LogWarning($"[直启] 无法定位游戏本体：{why}");
                return LaunchResult.Fail(why);
            }

            string? gameDir = DeriveGameDir(shippingExe);
            if (gameDir == null)
            {
                string msg = "无法从游戏本体路径推导游戏根目录：" + shippingExe;
                log.LogWarning($"[直启] {msg}");
                return LaunchResult.Fail(msg);
            }

            string deviceUdid = GetOrCreateDeviceUdid();
            byte[] payload;
            try
            {
                payload = BuildPayload(gameDir, deviceUdid);
            }
            catch (Exception ex)
            {
                log.LogWarning($"[直启] 构造握手数据失败：{ex.Message}");
                return LaunchResult.Fail(ex.Message);
            }

            MemoryMappedFile? mmf = null;
            string sectionName = string.Empty;
            try
            {
                // 共享内存重名会被系统拒绝（ERROR_ALREADY_EXISTS → IOException）：换名字重试
                for (int i = 0; i < MaxSectionAttempts && mmf == null; i++)
                {
                    string name = "SilverPalace_" + Guid.NewGuid().ToString("N");
                    try { mmf = MemoryMappedFile.CreateNew(name, SectionSize); sectionName = name; }
                    catch (IOException) { }
                }
                if (mmf == null)
                {
                    const string msg = "创建共享内存失败（多次重名）";
                    log.LogError($"[直启] {msg}");
                    return LaunchResult.Fail(msg);
                }

                // 显式清零整块再写密文：不依赖系统建页时的零填充行为，保证尾部没有脏数据
                using (var acc = mmf.CreateViewAccessor(0, SectionSize))
                {
                    acc.WriteArray(0, new byte[SectionSize], 0, SectionSize);
                    acc.WriteArray(0, payload, 0, payload.Length);
                }

                string keyArg = Encoding.ASCII.GetString(EncryptToBase64(Encoding.ASCII.GetBytes(sectionName)));
                string win64 = Path.GetDirectoryName(shippingExe)!;
                log.Log($"[直启] 握手共享内存已就绪（{sectionName}，{payload.Length} 字节密文），直接启动游戏本体：{shippingExe}");

                var psi = new ProcessStartInfo
                {
                    FileName = shippingExe,
                    Arguments = $"SilverPalace -Key={keyArg}",
                    WorkingDirectory = win64,       // 与原实现一致：工作目录为 Binaries\Win64
                    UseShellExecute = false,
                };
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    const string msg = "Process.Start 返回空，游戏本体未能启动";
                    log.LogError($"[直启] {msg}");
                    mmf.Dispose(); mmf = null;
                    return LaunchResult.Fail(msg);
                }

                // 共享内存句柄要一直持有到游戏退出（游戏读完握手数据前不能释放）
                var mmfRef = mmf;
                mmf = null;   // 所有权已交给 Cleanup，后续不再从外层释放
                void Cleanup()
                {
                    try { mmfRef.Dispose(); } catch { }
                    try { proc.Dispose(); } catch { }
                }
                try
                {
                    proc.EnableRaisingEvents = true;
                    proc.Exited += (_, _) => Cleanup();
                }
                catch { }

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < WindowWaitTimeoutMs)
                {
                    if (token.IsCancellationRequested)
                    {
                        TryKill(proc, proc.HasExited, log);
                        Cleanup();
                        return LaunchResult.Fail("已取消");
                    }

                    if (proc.HasExited)
                    {
                        int code = -1;
                        try { code = proc.ExitCode; } catch { }
                        Cleanup();
                        string msg = $"游戏进程提前退出（退出码 {code}，可能握手未通过或需要启动器更新基础包）";
                        log.LogWarning($"[直启] {msg}");
                        return LaunchResult.Fail(msg);
                    }

                    IntPtr hwnd = _windowFinder.FindWindowForProcess(proc.Id, GameConstants.GameWindowClass, GameConstants.GameWindowTitle);
                    if (hwnd != IntPtr.Zero)
                    {
                        log.Log($"[直启] 游戏窗口已就绪（0x{hwnd.ToInt64():X}，耗时 {sw.ElapsedMilliseconds} ms）");
                        return LaunchResult.Ok(hwnd);
                    }

                    await Task.Delay(200);
                }

                TryKill(proc, proc.HasExited, log);
                Cleanup();
                string timeoutMsg = $"{WindowWaitTimeoutMs / 1000} 秒内没等到游戏窗口";
                log.LogWarning($"[直启] {timeoutMsg}，已结束该进程");
                return LaunchResult.Fail(timeoutMsg);
            }
            catch (Exception ex)
            {
                mmf?.Dispose();
                log.LogWarning($"[直启] 启动游戏本体异常：{ex.Message}");
                return LaunchResult.Fail(ex.Message);
            }
        }

        private static void TryKill(Process proc, bool hasExited, ILogService log)
        {
            try
            {
                if (!hasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    log.LogWarning("[直启] 已结束未出窗口的直启游戏进程，避免回退启动器时双开冲突");
                }
            }
            catch { }
        }

        /// <summary>&lt;root&gt;\SilverPalace\Binaries\Win64\X.exe → &lt;root&gt;；找不到标记返回 null。</summary>
        private static string? DeriveGameDir(string shippingExe)
        {
            const string marker = @"\SilverPalace\Binaries\Win64\";
            string full = Path.GetFullPath(shippingExe);
            int idx = full.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            string root = full[..idx];
            return Directory.Exists(root) ? root : null;
        }

        /// <summary>AES-192-CBC + PKCS7，再 base64（ASCII 字节）。握手对 JSON 和共享内存名都用这套。</summary>
        private static byte[] EncryptToBase64(byte[] data)
        {
            using var aes = Aes.Create();
            aes.KeySize = 192;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = Key;
            aes.IV = Iv;
            using var enc = aes.CreateEncryptor();
            byte[] cipher = enc.TransformFinalBlock(data, 0, data.Length);
            return Encoding.ASCII.GetBytes(Convert.ToBase64String(cipher));
        }

        /// <summary>
        /// 构造写入共享内存的 JSON 密文。
        /// 字段与官方启动器保持一致（顺序也照抄参考实现）；真正被校验的是 5 段 Ticket。
        /// </summary>
        private static byte[] BuildPayload(string gameDir, string deviceUdid)
        {
            static string Hex() => Guid.NewGuid().ToString("N");
            string ticket = string.Join("|",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                Hex(), Hex(), Hex(), TicketTail);

            var obj = new Dictionary<string, string>
            {
                ["InstallDir"] = gameDir,
                ["Ticket"] = ticket,
                ["env"] = "official_cn_release",
                ["account"] = "",
                ["SubPlatform"] = "windows_release",
                ["TrackId"] = "",
                ["DeviceUDID"] = deviceUdid,
                ["IpcPipeName"] = "",
                ["ClickId"] = Hex(),
                ["heEpicEnv"] = "",
            };

            // UnsafeRelaxedJsonEscaping：中文路径按 UTF-8 原样输出（与参考实现 ensure_ascii=False 一致），
            // 避免被转义成 \uXXXX 后撑爆 1535 字节上限
            string json = JsonSerializer.Serialize(obj, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            byte[] raw = Encoding.UTF8.GetBytes(json);
            if (raw.Length > MaxJsonBytes)
                throw new InvalidOperationException($"握手 JSON 过长（{raw.Length} 字节，上限 {MaxJsonBytes}）");
            return EncryptToBase64(raw);
        }

        /// <summary>
        /// 设备标识（32 位小写 hex）：首次随机生成并落盘到 UserData\silverpalace_device_udid.txt，
        /// 之后固定复用——换机器/重装目录会重新生成，属于正常现象。
        /// </summary>
        private static string GetOrCreateDeviceUdid()
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "silverpalace_device_udid.txt");
                if (File.Exists(file))
                {
                    string saved = File.ReadAllText(file).Trim().ToLowerInvariant();
                    if (saved.Length == 32 && saved.All(Uri.IsHexDigit)) return saved;
                }
                string id = Guid.NewGuid().ToString("N");
                File.WriteAllText(file, id);
                return id;
            }
            catch
            {
                return Guid.NewGuid().ToString("N");
            }
        }
    }
}