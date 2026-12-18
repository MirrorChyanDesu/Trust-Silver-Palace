using System;
using System.IO;
namespace TrustSP.Helpers
{
    /// <summary>
    /// Npcap 安装检测：以 SharpPcap 真正依赖的 wpcap.dll 为硬性判据。
    /// 不再用"服务键/注册表键任一命中即已安装"——卸载后这些键常残留，会误报已安装。
    /// 不依赖 SharpPcap 加载（未装 Npcap 时加载 wpcap.dll 会抛 DllNotFoundException）。
    /// </summary>
    public static class NpcapDetector
    {
        /// <summary>检测 Npcap 是否已安装。全程无异常抛出，可安全在 UI 线程调用。</summary>
        public static bool IsInstalled()
        {
            // 硬性判据：System32\Npcap\wpcap.dll 存在。
            // 该 DLL 是 SharpPcap 加载与抓包的必需组件，卸载 Npcap 会删除它；
            // 服务键(npcap/npcap_wifi)与 SOFTWARE\Npcap 注册表键卸载后常残留，
            // 旧逻辑"三重探测任一命中即已安装"因此会误报（本机实测：DLL 已删、
            // npcap.sys 已删，但 npcap_wifi 服务键仍在 → 误判已安装，而网卡列表为空）。
            try
            {
                var dll = Path.Combine(Environment.SystemDirectory, "Npcap", "wpcap.dll");
                return File.Exists(dll);
            }
            catch
            {
                return false;
            }
        }
    }
}
