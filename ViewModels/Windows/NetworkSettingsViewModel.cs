using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SharpPcap;  
using SharpPcap.LibPcap;
using TrustSP.Helpers;
using TrustSP.Models.Position;
using TrustSP.Services;
using TrustSP.Services.Interfaces;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace TrustSP.ViewModels.Windows
{
    /// <summary>网卡列表项。PcapName 存配置用，DisplayName 仅用于显示。</summary>
    public sealed class NicItem
    {
        public string PcapName { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Ip { get; init; } = string.Empty;
        public string DisplayName => string.IsNullOrEmpty(Ip) ? Description : $"{Description}（{Ip}）";
    }
    /// <summary>
    /// 网卡设置弹窗：上段 Npcap 检测/下载，中段网卡选择，底部保存/取消。
    /// 保存结果写入 AppConfig.PositionCapture.CaptureDeviceName（仅定位链路使用）。
    /// </summary>
    public partial class NetworkSettingsViewModel : ObservableObject
    {
        private readonly IConfigService _configService;
        private readonly ILogService _logService;
        /// <summary>请求关闭窗口（由 View 订阅，避免 VM 依赖 Window 类型）。</summary>
        public event Action? CloseRequested;
        [ObservableProperty] private string _npcapStatusText = "未检测";
        [ObservableProperty] private Brush _npcapStatusBrush = Brushes.Orange;
        [ObservableProperty] private ObservableCollection<NicItem> _networkInterfaces = new();
        [ObservableProperty] private NicItem? _selectedNic;
        [ObservableProperty] private string _nicHintText = string.Empty;
        public NetworkSettingsViewModel(IConfigService configService, ILogService logService)
        {
            _configService = configService;
            _logService = logService;
            DetectNpcap();
            RefreshNicList();
        }
        // ---------- ① Npcap ----------
        [RelayCommand]
        private void DetectNpcap()
        {
            var installed = NpcapDetector.IsInstalled();
            NpcapStatusText = installed ? "✓ 已安装 Npcap" : "✗ 还没有安装 Npcap";
            NpcapStatusBrush = installed ? Brushes.Green : Brushes.Red;
        }
        [RelayCommand]
        private void OpenDownloadPage()
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://npcap.com/#download") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logService.Log($"[网卡设置] 打开 Npcap 官网失败: {ex.Message}");
            }
        }
        // ---------- ② 网卡列表 ----------
        [RelayCommand]
        private void RefreshNicList()
        {
            try
            {
                // 未装 Npcap 时访问 Instance 会抛 DllNotFoundException（wpcap.dll 缺失）
                var saved = _configService.Load().PositionCapture?.CaptureDeviceName ?? string.Empty;
                var list = LibPcapLiveDeviceList.Instance
                    .Select(d =>
                    {
                        var ip = d.Addresses
                            .FirstOrDefault(a => a.Addr?.ipAddress is IPAddress addr
                                                 && addr.AddressFamily == AddressFamily.InterNetwork)
                            ?.Addr?.ipAddress?.ToString() ?? string.Empty;
                        return new NicItem
                        {
                            PcapName = d.Name,
                            Description = d.Description ?? d.Name,
                            Ip = ip
                        };
                    })
                    .OrderByDescending(n => !string.IsNullOrEmpty(n.Ip))   // 有 IPv4 的排前面
                    .ToList();
                NetworkInterfaces = new ObservableCollection<NicItem>(list);
                SelectedNic = NetworkInterfaces.FirstOrDefault(n => n.PcapName == saved)
                              ?? NetworkInterfaces.FirstOrDefault();
                NicHintText = NetworkInterfaces.Count == 0
                    ? "未检测到网卡，请确认 Npcap 已安装"
                    : "请选择与游戏服务器通信的网卡（一般是有 IPv4 地址的那张）";
            }
            catch (DllNotFoundException)
            {
                NetworkInterfaces = new ObservableCollection<NicItem>();
                SelectedNic = null;
                NicHintText = "未检测到网卡，请确认 Npcap 已安装";
            }
            catch (Exception ex)
            {
                NetworkInterfaces = new ObservableCollection<NicItem>();
                SelectedNic = null;
                NicHintText = $"网卡列表加载失败：{ex.Message}";
                _logService.Log($"[网卡设置] 网卡列表加载失败: {ex.Message}");
            }
        }
        // ---------- ③ 保存 / 取消 ----------
        [RelayCommand]
        private void Save()
        {
            var config = _configService.Load();
            config.PositionCapture ??= new PositionCaptureConfig();
            config.PositionCapture.CaptureDeviceName = SelectedNic?.PcapName ?? string.Empty;
            _configService.Save(config);
            _logService.Log($"[网卡设置] 抓包网卡已保存: {SelectedNic?.DisplayName ?? "（未选择，自动选择）"}");
            CloseRequested?.Invoke();
        }
        [RelayCommand]
        private void Cancel() => CloseRequested?.Invoke();
    }
}
