using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Services.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Dps
{
    /// <summary>
    /// 设置面板。每个改动立即持久化，并通过 DisplayChanged 通知其他 VM 重排数字。
    /// </summary>
    public sealed class DpsSettingsViewModel : ObservableObject
    {
        private readonly DpsUiOptionsStore _store;
        private readonly IDpsCoreService _core;

        public string[] ResetModes { get; } = { "不重置", "5秒", "10秒", "30秒" };
        public string[] HistoryModes { get; } = { "每次战斗后保存", "手动保存", "不保存" };

        /// <summary>透明度/单位等显示项变化 → 榜单立即按新设置刷新。</summary>
        public event Action? DisplayChanged;

        /// <summary>返回按钮 → 通知窗口 VM 关闭覆盖层。</summary>
        public event Action? CloseRequested;

        public string Unit => _store.Options.Unit;

        public double Opacity
        {
            get => _store.Options.Opacity;
            set
            {
                if (Math.Abs(_store.Options.Opacity - value) < 0.001) return;
                _store.Options.Opacity = value;
                OnPropertyChanged();
                _store.Save();
                DisplayChanged?.Invoke();
            }
        }

        public bool IsUnitWan
        {
            get => _store.Options.Unit == "万";
            set
            {
                if (!value || _store.Options.Unit == "万") return;
                SetUnit("万");
            }
        }

        public bool IsUnitKmg
        {
            get => _store.Options.Unit == "K/M/G";
            set
            {
                if (!value || _store.Options.Unit == "K/M/G") return;
                SetUnit("K/M/G");
            }
        }

        public string ResetMode
        {
            get => _store.Options.ResetMode;
            set
            {
                if (_store.Options.ResetMode == value) return;
                _store.Options.ResetMode = value;
                OnPropertyChanged();
                _store.Save();
                // TODO(引擎接线): 脱战重置时长目前仅持久化，接入引擎重置逻辑时读取此值
            }
        }

        public string HistoryMode
        {
            get => _store.Options.HistoryMode;
            set
            {
                if (_store.Options.HistoryMode == value) return;
                _store.Options.HistoryMode = value;
                OnPropertyChanged();
                _store.Save();
                // TODO(引擎接线): 历史保存方式目前仅持久化，接入快照保存逻辑时读取此值
            }
        }

        public string DeviceInfoText =>
            string.IsNullOrEmpty(_store.Options.RememberedDeviceName)
                ? "未选择"
                : _store.Options.RememberedDeviceName;

        /// <summary>内核/抓包状态（真实接口只有 IsCoreRunning / IsCaptureRunning / CoreVersion，无 Status 对象）。</summary>
        public string StatusInfoText
        {
            get
            {
                if (!_core.IsCoreRunning) return "内核未运行";
                var text = $"内核 v{_core.CoreVersion}";
                text += _core.IsCaptureRunning ? " · 抓包中" : " · 未抓包";
                return text;
            }
        }

        public IRelayCommand CloseCommand { get; }

        public DpsSettingsViewModel(DpsUiOptionsStore store, IDpsCoreService core)
        {
            _store = store;
            _core = core;
            CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
        }

        private void SetUnit(string unit)
        {
            _store.Options.Unit = unit;
            OnPropertyChanged(nameof(Unit));
            OnPropertyChanged(nameof(IsUnitWan));
            OnPropertyChanged(nameof(IsUnitKmg));
            _store.Save();
            DisplayChanged?.Invoke();
        }
    }
}
