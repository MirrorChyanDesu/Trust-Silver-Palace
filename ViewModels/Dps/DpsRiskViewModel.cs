using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustSP.Models.Dps;
using TrustSP.Services.Dps;
using TrustSP.Services.Interfaces;

namespace TrustSP.ViewModels.Dps
{
    /// <summary>
    /// 启动弹窗（风险告知 + 选网卡 + 启动抓包）。
    /// 只负责"把抓包跑起来"，视图切换由 DpsWindowViewModel 响应事件完成。
    /// </summary>
    public sealed class DpsRiskViewModel : ObservableObject
    {
        private readonly IDpsCoreService _core;
        private readonly DpsUiOptionsStore _optionsStore;

        private DpsDeviceOption? _selectedDevice;
        private bool _riskAgreed;
        private bool _isProbing;
        private bool _isStarting;
        private string _probeText = string.Empty;
        private string _errorText = string.Empty;

        public ObservableCollection<DpsDeviceOption> Devices { get; } = new();

        /// <summary>启动成功后通知窗口 VM 切到主面板。</summary>
        public event Action? CaptureStarted;

        public DpsDeviceOption? SelectedDevice
        {
            get => _selectedDevice;
            set
            {
                SetProperty(ref _selectedDevice, value);
                StartCommand.NotifyCanExecuteChanged();
            }
        }

        public bool RiskAgreed
        {
            get => _riskAgreed;
            set
            {
                SetProperty(ref _riskAgreed, value);
                StartCommand.NotifyCanExecuteChanged();
            }
        }

        public bool IsProbing
        {
            get => _isProbing;
            private set
            {
                SetProperty(ref _isProbing, value);
                DetectCommand.NotifyCanExecuteChanged();
                StartCommand.NotifyCanExecuteChanged();
            }
        }

        public bool IsStarting
        {
            get => _isStarting;
            private set
            {
                SetProperty(ref _isStarting, value);
                StartCommand.NotifyCanExecuteChanged();
            }
        }

        public string ProbeText
        {
            get => _probeText;
            private set => SetProperty(ref _probeText, value);
        }

        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        public IAsyncRelayCommand DetectCommand { get; }
        public IAsyncRelayCommand StartCommand { get; }

        public DpsRiskViewModel(IDpsCoreService core, DpsUiOptionsStore optionsStore)
        {
            _core = core;
            _optionsStore = optionsStore;

            DetectCommand = new AsyncRelayCommand(DetectDevicesAsync, () => !IsProbing);
            StartCommand = new AsyncRelayCommand(StartCaptureAsync,
                () => RiskAgreed && SelectedDevice != null && !IsProbing && !IsStarting);

            // 记忆项：上次已同意风险则带回勾选状态
            RiskAgreed = _optionsStore.Options.RiskAgreed;
        }

        /// <summary>窗口打开时调用：尚未探测过则自动探测一次。</summary>
        public async void EnsureDetectedAsync()
        {
            if (Devices.Count > 0 || IsProbing) return;
            await DetectDevicesAsync();
        }

        private async Task DetectDevicesAsync()
        {
            IsProbing = true;
            ErrorText = string.Empty;
            ProbeText = "正在探测网卡与游戏进程…";
            try
            {
                var result = await _core.DetectAsync(CancellationToken.None);

                Devices.Clear();
                foreach (var d in result.Devices)
                {
                    Devices.Add(new DpsDeviceOption
                    {
                        // Name = Npcap 内部设备名，原样传给引擎，不用于显示
                        Name = d.Name,
                        // 显示 = 网卡描述 + IP 列表（Ipv4 是 List<string>，必须 Join，不能直接插值）
                        DisplayName = BuildDisplayName(d.Description, d.Ipv4),
                    });
                }

                // 优先选中：上次记忆的网卡 → 引擎推荐网卡 → 第一个
                // 注：RecommendedDevice 若不是 string 而是设备对象，把比较改成 .Name
                var remembered = _optionsStore.Options.RememberedDeviceName;
                SelectedDevice =
                    Devices.FirstOrDefault(d => d.Name == remembered)
                    ?? Devices.FirstOrDefault(d => d.Name == result.RecommendedDevice)
                    ?? Devices.FirstOrDefault();

                ProbeText = result.GameProcessDetected
                    ? $"已检测到游戏进程 · 推荐网卡：{result.RecommendedDevice ?? "无"}"
                    : "未检测到游戏进程，请确认游戏已启动后点 ↻ 重新探测";
            }
            catch (Exception ex)
            {
                ProbeText = "探测失败";
                ErrorText = ex.Message;
            }
            finally
            {
                IsProbing = false;
            }
        }

        /// <summary>
        /// 网卡显示名：描述 + IPv4 列表。
        /// Ipv4 是 List&lt;string&gt;（一张网卡可绑多个 IP），直接字符串插值会打出 List 的类型名。
        /// </summary>
        private static string BuildDisplayName(string? description, List<string>? ipv4)
        {
            var desc = string.IsNullOrWhiteSpace(description) ? "未命名网卡" : description!;
            var ips = ipv4 is { Count: > 0 } ? string.Join(" / ", ipv4.Where(ip => !string.IsNullOrWhiteSpace(ip))) : string.Empty;
            return string.IsNullOrEmpty(ips) ? desc : $"{desc}  ({ips})";
        }

        private async Task StartCaptureAsync()
        {
            if (SelectedDevice == null) return;

            IsStarting = true;
            ErrorText = string.Empty;
            try
            {
                // 引擎只认 Npcap 内部名（\Device\NPF_{...}），不是显示名
                await _core.StartCaptureAsync(SelectedDevice.Name, CancellationToken.None);

                // 记忆选择，下次自动带入
                _optionsStore.Options.RememberedDeviceName = SelectedDevice.Name;
                _optionsStore.Options.RiskAgreed = true;
                _optionsStore.Save();

                CaptureStarted?.Invoke();
            }
            catch (Exception ex)
            {
                ErrorText = $"启动抓包失败：{ex.Message}";
            }
            finally
            {
                IsStarting = false;
            }
        }
    }
}
