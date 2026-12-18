using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Dps
{
    /// <summary>
    /// 角色技能详情。数据 = 每秒推送的 BattleSummary 里按 CharId 过滤 Skills。
    /// 引擎无暴击数据（逐击 crit 字段全 null），因此本表 7 列，不设暴击率列。
    /// </summary>
    public sealed class DpsCharacterDetailViewModel : ObservableObject, IDisposable
    {
        private readonly IDpsCoreService _core;
        private readonly DpsSettingsViewModel _settings;
        private readonly IDispatcherService _dispatcherService;

        private DpsBattleSummaryDto? _lastSummary;
        private int _currentCharId;

        private string _headerName = string.Empty;
        private string _headerCharId = string.Empty;
        private string _attributeText = string.Empty;
        private string? _attributeIconPath;
        private string? _avatarPath;
        private string _initial = "?";
        private string _summaryText = string.Empty;
        private bool _hasData;

        public ObservableCollection<DpsSkillRowVm> Skills { get; } = new();

        /// <summary>返回按钮 → 通知窗口 VM 关闭覆盖层。</summary>
        public event Action? CloseRequested;

        public string HeaderName
        {
            get => _headerName;
            private set => SetProperty(ref _headerName, value);
        }

        public string HeaderCharId
        {
            get => _headerCharId;
            private set => SetProperty(ref _headerCharId, value);
        }

        public string AttributeText
        {
            get => _attributeText;
            private set => SetProperty(ref _attributeText, value);
        }

        public string? AttributeIconPath
        {
            get => _attributeIconPath;
            private set => SetProperty(ref _attributeIconPath, value);
        }

        public string? AvatarPath
        {
            get => _avatarPath;
            private set
            {
                if (!SetProperty(ref _avatarPath, value)) return;
                OnPropertyChanged(nameof(HasAvatar));
            }
        }

        /// <summary>头像是否可用（bool 供 BooleanToVisibilityConverter 使用；string 直接绑会转换失败恒为 Collapsed）。</summary>
        public bool HasAvatar => !string.IsNullOrEmpty(_avatarPath);

        public string Initial
        {
            get => _initial;
            private set => SetProperty(ref _initial, value);
        }

        public string SummaryText
        {
            get => _summaryText;
            private set => SetProperty(ref _summaryText, value);
        }

        public bool HasData
        {
            get => _hasData;
            private set => SetProperty(ref _hasData, value);
        }

        public IRelayCommand CloseCommand { get; }

        public DpsCharacterDetailViewModel(IDpsCoreService core, DpsSettingsViewModel settings, IDispatcherService dispatcherService)
        {
            _core = core;
            _settings = settings;
            _dispatcherService = dispatcherService;
            CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());

            _core.BattleSummaryReceived += OnSummaryReceived;
            _settings.DisplayChanged += OnDisplayChanged;
        }

        /// <summary>窗口 VM 在打开详情前调用。</summary>
        public void Load(int charId)
        {
            _currentCharId = charId;
            DpsDispatcher.Run(_dispatcherService, () => { if (_lastSummary != null) Rebuild(_lastSummary); });
        }

        private void OnSummaryReceived(DpsBattleSummaryDto dto)
        {
            DpsDispatcher.Run(_dispatcherService, () =>
            {
                _lastSummary = dto;
                if (_currentCharId > 0) Rebuild(dto);
            });
        }

        private void OnDisplayChanged()
        {
            DpsDispatcher.Run(_dispatcherService, () => { if (_lastSummary != null && _currentCharId > 0) Rebuild(_lastSummary); });
        }

        private void Rebuild(DpsBattleSummaryDto dto)
        {
            var unit = _settings.Unit;
            var mine = dto.Skills.Where(s => s.CharId == _currentCharId)
                                 .OrderByDescending(s => s.Damage)
                                 .ToList();

            var firstName = mine.Count > 0 ? mine[0].CharName : string.Empty;
            HeaderName = firstName;
            HeaderCharId = _currentCharId.ToString();
            var attr = TrustSP.Services.Dps.DpsCharacterTable.GetAttribute((uint)_currentCharId) ?? string.Empty;
            AttributeText = attr;
            AttributeIconPath = TrustSP.Helpers.Utils.DpsAttributeIconCatalog.Resolve(attr);
            AvatarPath = TrustSP.Helpers.Utils.DpsAvatarCatalog.Resolve((uint)_currentCharId);
            Initial = string.IsNullOrEmpty(firstName) ? "?" : firstName[..1];
            HasData = mine.Count > 0;

            var total = mine.Sum(s => (double)s.Damage);
            var hits = mine.Sum(s => (long)s.Hits);
            var max = mine.Count > 0 ? Math.Max(mine.Max(s => (double)s.Damage), 1) : 1;
            var dur = Math.Max((double)dto.DurationSeconds, 1);

            Skills.Clear();
            for (var i = 0; i < mine.Count; i++)
            {
                var s = mine[i];
                Skills.Add(new DpsSkillRowVm
                {
                    Rank = i + 1,
                    Name = string.IsNullOrEmpty(s.Name) ? s.AbilityName ?? "(未知技能)" : s.Name,
                    Hits = (int)s.Hits,
                    DamageText = DpsFormat.Damage(s.Damage, unit),
                    DpsText = DpsFormat.PerSecond((double)s.Damage / dur, unit),
                    AvgDamageText = s.Hits > 0 ? DpsFormat.Damage((double)s.Damage / s.Hits, unit) : "0",
                    ShareText = total > 0 ? DpsFormat.Percent(s.Damage * 100.0 / total) : "0%",
                    BarRatio = s.Damage / max,
                });
            }

            SummaryText = $"共 {mine.Count} 个技能 · 总伤害 {DpsFormat.Damage(total, unit)} · " +
                          $"DPS {DpsFormat.PerSecond(total / dur, unit)} · 命中 {hits:N0}";
        }

        public void Dispose()
        {
            _core.BattleSummaryReceived -= OnSummaryReceived;
            _settings.DisplayChanged -= OnDisplayChanged;
        }
    }
}
