using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.TaskConfigs
{
    /// <summary>
    /// 鱼获大作战（版本活动·捕鱼）配置。
    /// 捕鱼次数持久化；鱼池清空后决策（关机 / 停止捕鱼大作战）为两个独立开关。
    /// </summary>
    public partial class FishingCatchBattleConfig : ObservableObject
    {
        /// <summary>捕鱼次数（识别到「点击空白继续」按 Esc 结束一轮时 +1）。</summary>
        [ObservableProperty] private int _fishCount = 0;

        /// <summary>鱼池清空后：关机（shutdown /s /t 60，可取消）。</summary>
        [ObservableProperty] private bool _shutdownOnPondEmpty = false;

        /// <summary>鱼池清空后：停止捕鱼大作战。</summary>
        [ObservableProperty] private bool _stopOnPondEmpty = false;
    }
}
