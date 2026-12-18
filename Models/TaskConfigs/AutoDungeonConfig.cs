using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustSP.Models.TaskConfigs
{
    public partial class AutoDungeonConfig : ObservableObject
    {
        [ObservableProperty] private bool _useDenoisingSolution = false;
        [ObservableProperty] private double _challengeCount = 1;

        // 滚动列表时若物理光标被玩家手动移走（鼠标被抢走），静默等待的秒数；
        // 等待期间不注入任何输入，把鼠标完全让给玩家，到时再把光标移回列表锚点继续滚动。
        // 0 = 不等待，立即把光标抢回继续。
        [ObservableProperty] private double _mouseGrabWaitSeconds = 3;

        [ObservableProperty] private string _experienceTarget = "合订本";
        [ObservableProperty] private string _experienceDifficulty = "I";

        [ObservableProperty] private string _abilityMaterialTarget = "小心鸽子";
        [ObservableProperty] private string _abilityMaterialDifficulty = "I";

        [ObservableProperty] private string _arcPlateTarget = "泡影罐头·苹果核";
        [ObservableProperty] private string _arcPlateDifficulty = "I";

        [ObservableProperty] private string _emptyCurtainTarget = "钟表把戏";
        [ObservableProperty] private string _emptyCurtainDifficulty = "I";

        [ObservableProperty] private string _pilgrimageTarget = "墨菲克斯";
        [ObservableProperty] private string _huntTarget = "音霸魔王";
    }
}
