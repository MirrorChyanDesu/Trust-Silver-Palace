using System.Buffers.Binary;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Services.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.Models.Dps
{
    /// <summary>
    /// 角色阵亡事件（Model 层）。数据来源为 field 146 结算包，字节偏移由 UDP/Death.pcapng 实测标定：
    ///   角色 ID @43（4 字节 ASCII 数字）、当前 HP @52（float32）、阵亡标志 @60（int32，活着=0 / 阵亡=1）、
    ///   最后一击伤害 @81（int32 负值取反）。
    /// 三份阵亡样本（黑羽1042 / 安魂曲1004 / 阿德勒1033）均复现同一规律。
    /// </summary>
    public sealed class DpsCharacterDeathDto
    {
        public uint CharId { get; init; }
        public string Name { get; init; } = "";
        public string Attribute { get; init; } = "";
        public double RelativeTimeSeconds { get; init; }
        public float HpAfter { get; init; }
        public double KillingBlowDamage { get; init; }
        public bool IsConfirmed { get; set; }

        /// <summary>
        /// 从结算 payload 判定是否为阵亡包，并提取阵亡角色。
        /// 命中条件：偏移 60 的 int32 == 1 且偏移 43 是 4 位 ASCII 数字角色 ID。
        /// </summary>
        public static bool TryParse(
            ReadOnlySpan<byte> payload, DateTimeOffset battleStart, DateTimeOffset now,
            out DpsCharacterDeathDto? dto)
        {
            dto = null;
            // 阵亡标志 @60：需要至少 64 字节（普通伤害包实测 117 字节）。
            if (payload.Length < 64) return false;
            if (BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(60, 4)) != 1) return false;

            // 角色 ID @43：4 字节 ASCII 数字串（实测 "1042" / "1004" / "1033"）。
            if (payload.Length < 47) return false;
            uint charId = 0;
            for (var i = 0; i < 4; i++)
            {
                var b = payload[43 + i];
                if (b < (byte)'0' || b > (byte)'9') return false;
                charId = charId * 10 + (uint)(b - (byte)'0');
            }
            if (charId == 0) return false;

            // HP @52（阵亡包实测为 1.0，不是 0）；伤害 @81（最后一击，负值取反）。
            var hp = payload.Length >= 56
                ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(52, 4)))
                : 0f;
            double damage = 0;
            if (payload.Length >= 85)
            {
                var raw = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(81, 4));
                if (raw < 0) damage = -(double)raw;
            }

            dto = new DpsCharacterDeathDto
            {
                CharId = charId,
                Name = DpsCharacterTable.GetName(charId) ?? $"#{charId}",
                Attribute = DpsCharacterTable.GetAttribute(charId) ?? "未知",
                RelativeTimeSeconds = Math.Max(0, (now - battleStart).TotalSeconds),
                HpAfter = hp,
                KillingBlowDamage = damage
            };
            return true;
        }
    }
}

namespace TrustSP.ViewModels.Pages
{
    using TrustSP.Models.Dps;

    /// <summary>阵亡记录行模型（ViewModel 层）。</summary>
    public sealed partial class DpsCharacterDeathRowVm : ObservableObject
    {
        public uint CharId { get; }
        public string Name { get; }
        public string Attribute { get; }
        public string Initial { get; }
        public string? AvatarPath { get; }
        public bool HasAvatar => AvatarPath is not null;
        public string TimeStr { get; }
        public string HpStr { get; }
        public string DamageStr { get; }

        [ObservableProperty] private bool _isConfirmed;

        public DpsCharacterDeathRowVm(DpsCharacterDeathDto dto)
        {
            CharId = dto.CharId;
            Name = dto.Name;
            Attribute = dto.Attribute;
            Initial = Name.Length > 0 ? Name[..1] : "?";
            AvatarPath = Helpers.Utils.DpsAvatarCatalog.Resolve(CharId);
            TimeStr = dto.RelativeTimeSeconds.ToString("0.0") + "s";
            HpStr = dto.HpAfter.ToString("0.0");
            DamageStr = dto.KillingBlowDamage.ToString("N0");
            IsConfirmed = dto.IsConfirmed;
        }

        /// <summary>75 字节死亡确认包到达后调用，把行标记为已确认。</summary>
        public void MarkConfirmed() => IsConfirmed = true;
    }

    /// <summary>
    /// 角色阵亡追踪 VM（ViewModel 层）：订阅式接收阵亡事件，经 IDispatcherService 派发到 UI。
    /// 数据入口为 ApplyDeath / MarkConfirmed / Reset，由宿主（DpsAnalysisPageViewModel）在 Core 事件回调里调用。
    /// </summary>
    public sealed partial class DpsCharacterDeathViewModel : ObservableObject, IDisposable
    {
        private readonly IDispatcherService _dispatcherService;
        private DateTimeOffset _lastDeathAt = DateTimeOffset.MinValue;
        private uint _lastDeathCharId;
        private bool _disposed;

        public ObservableCollection<DpsCharacterDeathRowVm> Deaths { get; } = new();

        [ObservableProperty] private string _lastDeathText = "暂无阵亡记录";
        [ObservableProperty] private int _deathCount;
        [ObservableProperty] private bool _hasDeaths;

        public DpsCharacterDeathViewModel(IDispatcherService dispatcherService)
        {
            _dispatcherService = dispatcherService;
        }

        /// <summary>
        /// 收到一条阵亡事件。同一角色 2 秒内的重复包会被去重（防止重传/双 lane 重复记账）。
        /// </summary>
        public void ApplyDeath(DpsCharacterDeathDto dto)
        {
            if (_disposed || dto is null) return;
            _dispatcherService.BeginInvoke(() =>
            {
                if (_disposed) return;
                var now = DateTimeOffset.UtcNow;
                if (Deaths.Count > 0 && _lastDeathCharId == dto.CharId
                    && now - _lastDeathAt < TimeSpan.FromSeconds(2)) return;

                Deaths.Insert(0, new DpsCharacterDeathRowVm(dto));
                _lastDeathCharId = dto.CharId;
                _lastDeathAt = now;
                LastDeathText = $"{dto.Name} 阵亡 · {dto.RelativeTimeSeconds:0.0}s";
                DeathCount = Deaths.Count;
                HasDeaths = true;
            });
        }

        /// <summary>按角色 ID 找到最近一条阵亡记录并标记为已确认（75 字节死亡包到达时调用）。</summary>
        public void MarkConfirmed(uint charId)
        {
            if (_disposed) return;
            _dispatcherService.BeginInvoke(() =>
            {
                if (_disposed) return;
                var row = Deaths.FirstOrDefault(item => item.CharId == charId);
                row?.MarkConfirmed();
            });
        }

        /// <summary>清空本场阵亡记录（重置战斗 / 开启新抓包时调用）。</summary>
        [RelayCommand]
        private void ClearDeaths()
        {
            _dispatcherService.BeginInvoke(() =>
            {
                Deaths.Clear();
                _lastDeathCharId = 0;
                _lastDeathAt = DateTimeOffset.MinValue;
                LastDeathText = "暂无阵亡记录";
                DeathCount = 0;
                HasDeaths = false;
            });
        }

        public void Reset() => ClearDeathsCommand.Execute(null);

        public void Dispose() => _disposed = true;
    }
}
