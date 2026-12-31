using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using FamilyLaptopManager.Client.Services;
using FamilyLaptopManager.Client.Views;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Network;
using FamilyLaptopManager.Shared.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Client.ViewModels;

/// <summary>
/// ViewModel chính của ứng dụng Client (Windows 10) — v1.1.0.
/// Tự kết nối SignalR cục bộ để nhận thông báo, tự đồng bộ &amp; báo cáo thực thi chính sách
/// theo mô hình Administrator Authority, theo dõi thời gian Screen Time thực tế và
/// chỉ chia sẻ màn hình khi có chấp thuận rõ ràng kèm thanh chỉ báo đỏ nổi trên màn hình.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject
{
    private const string SecretKeyDeviceId = "client.paired.device_id";
    private const string SecretKeyDeviceToken = "client.paired.device_token";
    private const string SecretKeyExitPasswordHash = "client.admin_exit_password_hash";

    private readonly IVpnInterfaceDetector _vpnDetector;
    private readonly INetworkService _networkService;
    private readonly ISecretStore _secretStore;
    private readonly ConnectionConfigStore _configStore;
    private readonly ClientPolicyCacheStore _policyCacheStore;
    private readonly StartupRegistrationService _startupService;
    private readonly ScreenTimeMonitorService _screenTimeMonitor;
    private readonly ConsentScreenShareService _screenShareService;
    private readonly ClientActivityMonitorService _activityMonitor;
    private readonly ClientWebSafetyMonitorService _webSafetyMonitor;
    private readonly ClientThemeService _themeService;
    private readonly NetworkOptions _networkOptions;
    private readonly ILogger<MainWindowViewModel> _logger;

    private string? _cachedExitPasswordHash;
    private string _customAccentHex = "#2563EB";
    private string _themeModeLabel = "Chế độ Tối";
    private string _currentThemeBadge = "Xanh Dương";
    private string _themeFeedbackText = string.Empty;

    private Action<string, string>? _trayNotifier;
    private ActiveSupportBannerWindow? _activeBannerWindow;
    private readonly HashSet<Guid> _promptedConsentRequestIds = [];
    private Guid _cachedLocalDeviceId;

    private string _deviceName = Environment.MachineName;
    private string _localVpnIp = "Chưa phát hiện";
    private string _radminStatusText = "Đang kiểm tra...";
    private string _pairingStatusText = "Chưa ghép nối — bấm 'Đăng ký máy Client này' để kết nối với Server cục bộ";
    private string _realtimeStateText = "Disconnected";
    private string _allowedAdminIp = string.Empty;
    private string _generatedPairingCode = "—";
    private string _pairingCodeExpiryText = string.Empty;
    private string _serviceStatusMessage = "Chưa kiểm tra dịch vụ Server cục bộ.";
    private string _policyBannerText = "Chưa đồng bộ chính sách từ Server.";
    private string _screenTimeSummary = "Chưa có chính sách thời gian sử dụng được áp dụng.";
    private string _screenTimeUsageText = "Đã dùng hôm nay: 0 phút";
    private double _screenTimeUsagePercent;
    private string _activeScheduleText = "Không có khung giờ đặc biệt hiện tại.";
    private string _webSafetyStatusText = "An toàn duyệt web gia đình: Đang bật (chỉ đọc lịch sử tên miền & cảnh báo web đỏ đen/DNS Cache; không đọc mật khẩu/cookie).";
    private string _supportSubject = string.Empty;
    private string _supportDescription = string.Empty;
    private string _supportStatusMessage = string.Empty;
    private string _activeSupportIndicator = "Không có phiên hỗ trợ nào đang hoạt động.";
    private bool _startWithWindows;
    private DateTimeOffset _lastCheckedUtc = DateTimeOffset.UtcNow;
    private bool _isBusy;

    private SavedConnectionProfile _profile = new();

    public MainWindowViewModel(
        IVpnInterfaceDetector vpnDetector,
        INetworkService networkService,
        ISecretStore secretStore,
        ConnectionConfigStore configStore,
        ClientPolicyCacheStore policyCacheStore,
        StartupRegistrationService startupService,
        ScreenTimeMonitorService screenTimeMonitor,
        ConsentScreenShareService screenShareService,
        ClientActivityMonitorService activityMonitor,
        ClientWebSafetyMonitorService webSafetyMonitor,
        ClientThemeService themeService,
        IOptions<NetworkOptions> networkOptions,
        ILogger<MainWindowViewModel> logger)
    {
        _vpnDetector = vpnDetector;
        _networkService = networkService;
        _secretStore = secretStore;
        _configStore = configStore;
        _policyCacheStore = policyCacheStore;
        _startupService = startupService;
        _screenTimeMonitor = screenTimeMonitor;
        _screenShareService = screenShareService;
        _activityMonitor = activityMonitor;
        _webSafetyMonitor = webSafetyMonitor;
        _themeService = themeService;
        _networkOptions = networkOptions.Value;
        _logger = logger;

        ThemePresets = _themeService.Presets;
        SyncThemeUiLabels();

        _startWithWindows = _startupService.IsEnabled();

        AppPolicies = new ObservableCollection<AppPolicyDto>();
        ScheduleRules = new ObservableCollection<DailyScheduleRuleDto>();
        Notifications = new ObservableCollection<NotificationDto>();
        SupportRequests = new ObservableCollection<SupportRequestDto>();
        AuditLogs = new ObservableCollection<AuditLogDto>();

        RefreshNetworkCommand = new RelayCommand(RefreshNetworkInfo);
        SaveAdminConfigCommand = new RelayCommand(async () => await SaveAdminConfigAsync(), () => !IsBusy);
        CheckLocalServerCommand = new RelayCommand(async () => await CheckLocalServerAsync(), () => !IsBusy);
        RegisterThisClientCommand = new RelayCommand(async () => await RegisterLocalClientAsync(), () => !IsBusy);
        GeneratePairingCodeCommand = new RelayCommand(async () => await GeneratePairingCodeAsync(), () => !IsBusy);
        RefreshPortalDataCommand = new RelayCommand(async () => await RefreshPortalDataAsync(), () => !IsBusy);
        SubmitSupportRequestCommand = new RelayCommand(async () => await SubmitSupportRequestAsync(), () => !IsBusy);
        CancelSupportRequestCommand = new RelayCommand<SupportRequestDto>(async r => await CancelSupportRequestAsync(r));
        AcceptSupportSessionCommand = new RelayCommand<SupportRequestDto>(async r => await SubmitSessionConsentAsync(r, true));
        RejectSupportSessionCommand = new RelayCommand<SupportRequestDto>(async r => await SubmitSessionConsentAsync(r, false));
        EndSupportSessionCommand = new RelayCommand<SupportRequestDto>(async r => await EndSupportSessionAsync(r));
        UnpairLocallyCommand = new RelayCommand(async () => await UnpairLocallyAsync(), () => !IsBusy);
        SelectThemePresetCommand = new RelayCommand<ClientThemePreset>(ApplyThemePreset);
        ApplyCustomHexCommand = new RelayCommand(ApplyCustomHexTheme);
        ToggleDarkModeCommand = new RelayCommand(ToggleThemeDarkMode);

        WireRealtimeEvents();
        WireScreenTimeEvents();

        RefreshNetworkInfo();
        _ = LoadInitialStateAsync();
    }

    public string DeviceName { get => _deviceName; private set => SetProperty(ref _deviceName, value); }
    public string WindowsUser => Environment.UserName;
    public int ServicePort => _networkOptions.Port;
    public string TransportModeLabel => _networkOptions.TransportMode.ToString();

    public ObservableCollection<AppPolicyDto> AppPolicies { get; }
    public ObservableCollection<DailyScheduleRuleDto> ScheduleRules { get; }
    public ObservableCollection<NotificationDto> Notifications { get; }
    public ObservableCollection<SupportRequestDto> SupportRequests { get; }
    public ObservableCollection<AuditLogDto> AuditLogs { get; }
    public IReadOnlyList<ClientThemePreset> ThemePresets { get; }

    public string CustomAccentHex { get => _customAccentHex; set => SetProperty(ref _customAccentHex, value); }
    public string ThemeModeLabel { get => _themeModeLabel; private set => SetProperty(ref _themeModeLabel, value); }
    public string CurrentThemeBadge { get => _currentThemeBadge; private set => SetProperty(ref _currentThemeBadge, value); }
    public string ThemeFeedbackText { get => _themeFeedbackText; private set => SetProperty(ref _themeFeedbackText, value); }

    public string LocalVpnIp { get => _localVpnIp; private set => SetProperty(ref _localVpnIp, value); }
    public string RadminStatusText { get => _radminStatusText; private set => SetProperty(ref _radminStatusText, value); }
    public string PairingStatusText { get => _pairingStatusText; private set => SetProperty(ref _pairingStatusText, value); }
    public string RealtimeStateText { get => _realtimeStateText; private set => SetProperty(ref _realtimeStateText, value); }
    public string AllowedAdminIp { get => _allowedAdminIp; set => SetProperty(ref _allowedAdminIp, value); }
    public string GeneratedPairingCode { get => _generatedPairingCode; private set => SetProperty(ref _generatedPairingCode, value); }
    public string PairingCodeExpiryText { get => _pairingCodeExpiryText; private set => SetProperty(ref _pairingCodeExpiryText, value); }
    public string ServiceStatusMessage { get => _serviceStatusMessage; private set => SetProperty(ref _serviceStatusMessage, value); }
    public string PolicyBannerText { get => _policyBannerText; private set => SetProperty(ref _policyBannerText, value); }
    public string ScreenTimeSummary { get => _screenTimeSummary; private set => SetProperty(ref _screenTimeSummary, value); }
    public string ScreenTimeUsageText { get => _screenTimeUsageText; private set => SetProperty(ref _screenTimeUsageText, value); }
    public double ScreenTimeUsagePercent { get => _screenTimeUsagePercent; private set => SetProperty(ref _screenTimeUsagePercent, value); }
    public string ActiveScheduleText { get => _activeScheduleText; private set => SetProperty(ref _activeScheduleText, value); }
    public string WebSafetyStatusText { get => _webSafetyStatusText; private set => SetProperty(ref _webSafetyStatusText, value); }
    public string SupportSubject { get => _supportSubject; set => SetProperty(ref _supportSubject, value); }
    public string SupportDescription { get => _supportDescription; set => SetProperty(ref _supportDescription, value); }
    public string SupportStatusMessage { get => _supportStatusMessage; private set => SetProperty(ref _supportStatusMessage, value); }
    public string ActiveSupportIndicator { get => _activeSupportIndicator; private set => SetProperty(ref _activeSupportIndicator, value); }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (_startWithWindows == value) return;

            // Tắt tự khởi động yêu cầu mật khẩu Admin nếu đã thiết lập
            if (!value && !string.IsNullOrWhiteSpace(_cachedExitPasswordHash))
            {
                _ = TryDisableStartupWithAdminPasswordAsync();
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _startWithWindows, value))
            {
                try
                {
                    _startupService.SetEnabled(value);
                    ServiceStatusMessage = value
                        ? "Đã bật tùy chọn tự khởi động cùng Windows khi đăng nhập."
                        : "Đã tắt tự khởi động cùng Windows.";
                }
                catch (Exception ex)
                {
                    ServiceStatusMessage = $"Không thể cập nhật thiết lập khởi động: {ex.Message}";
                }
            }
        }
    }

    private async Task TryDisableStartupWithAdminPasswordAsync()
    {
        var allowed = await VerifyAdminPasswordInteractiveAsync("Tắt tự khởi động cùng Windows");
        if (!allowed) return;
        _startupService.SetEnabled(false);
        RunOnUiThread(() =>
        {
            _startWithWindows = false;
            OnPropertyChanged(nameof(StartWithWindows));
            ServiceStatusMessage = "Đã tắt tự khởi động cùng Windows (đã xác thực mật khẩu Admin).";
        });
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public DateTimeOffset LastCheckedUtc
    {
        get => _lastCheckedUtc;
        private set
        {
            if (SetProperty(ref _lastCheckedUtc, value))
            {
                OnPropertyChanged(nameof(LastCheckedDisplay));
            }
        }
    }

    public string LastCheckedDisplay => LastCheckedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");

    public ICommand RefreshNetworkCommand { get; }
    public ICommand SaveAdminConfigCommand { get; }
    public ICommand CheckLocalServerCommand { get; }
    public ICommand RegisterThisClientCommand { get; }
    public ICommand GeneratePairingCodeCommand { get; }
    public ICommand RefreshPortalDataCommand { get; }
    public ICommand SubmitSupportRequestCommand { get; }
    public ICommand CancelSupportRequestCommand { get; }
    public ICommand AcceptSupportSessionCommand { get; }
    public ICommand RejectSupportSessionCommand { get; }
    public ICommand EndSupportSessionCommand { get; }
    public ICommand UnpairLocallyCommand { get; }
    public ICommand SelectThemePresetCommand { get; }
    public ICommand ApplyCustomHexCommand { get; }
    public ICommand ToggleDarkModeCommand { get; }

    public void SetTrayNotifier(Action<string, string> notifier) => _trayNotifier = notifier;

    public void RefreshNetworkInfo()
    {
        VpnInterfaceInfoDto? vpn = _vpnDetector.DetectPreferredVpnInterface(_networkOptions.PreferredVpnInterfaceName);
        if (vpn is not null)
        {
            LocalVpnIp = vpn.IpAddress;
            RadminStatusText = $"Đã phát hiện {vpn.InterfaceName} (Đang hoạt động)";
            _logger.LogInformation("Client phát hiện giao diện Radmin VPN: {Interface} ({Ip})", vpn.InterfaceName, vpn.IpAddress);
        }
        else
        {
            LocalVpnIp = "Chưa phát hiện";
            RadminStatusText = "Chưa thấy Radmin VPN đang kết nối";
            _logger.LogWarning("Client chưa phát hiện giao diện Radmin VPN đang hoạt động.");
        }

        LastCheckedUtc = DateTimeOffset.UtcNow;
    }

    private void WireRealtimeEvents()
    {
        _networkService.ConnectionStateChanged += (_, state) =>
            RunOnUiThread(() => RealtimeStateText = state.ToString());

        if (_networkService is not RadminVpnNetworkService radmin)
        {
            return;
        }

        // Tự động làm mới JWT cục bộ cho Client mỗi khi token hết hạn hoặc sau khi Server vừa khởi động lại!
        radmin.SetTokenRefreshHandler(RefreshLocalAccessTokenAsync);

        radmin.RegisterHubHandler<NotificationDto>("NotificationReceived", notification =>
        {
            _ = HandleNotificationReceivedAsync(notification);
        });

        radmin.RegisterHubHandler<PolicyUpdatedEventDto>("PolicyUpdated", policyEvent =>
        {
            _ = HandlePolicyUpdatedAsync(policyEvent);
        });

        radmin.RegisterHubHandler<ClientRemoteConfigDto>("ClientConfigUpdated", cfg =>
        {
            _ = HandleRemoteConfigUpdatedAsync(cfg);
        });

        radmin.RegisterHubHandler<SupportRequestDto>("SupportSessionUpdated", support =>
        {
            _ = HandleSupportSessionUpdatedAsync(support);
        });

        radmin.RegisterHubHandler<RemoteActionBroadcastDto>("RemoteActionRequested", action =>
        {
            _ = HandleRemoteActionRequestedAsync(action);
        });

        radmin.RegisterHubHandler<StagedUpdateInfoDto>("UpdateStaged", staged =>
        {
            RunOnUiThread(() =>
                ServiceStatusMessage = $"Admin ({staged.StagedByAdmin}) đã gửi bản cập nhật v{staged.Version} (đã xác minh SHA-256).");
            _trayNotifier?.Invoke(
                "Đã nhận bản cập nhật mới từ Admin",
                $"Phiên bản v{staged.Version} đã sẵn sàng và xác minh toàn vẹn SHA-256.");
        });

        radmin.RegisterHubHandler<ApplyUpdateResponseDto>("UpdateApplying", applying =>
        {
            RunOnUiThread(() =>
                ServiceStatusMessage = $"Đang tự cập nhật lên v{applying.TargetVersion} — ứng dụng sẽ tự khởi động lại sau vài giây...");
            _trayNotifier?.Invoke(
                $"Đang cập nhật lên v{applying.TargetVersion}",
                "Ứng dụng sẽ tự khởi động lại trong giây lát (giữ nguyên dữ liệu và chứng thư).");
        });

        radmin.RegisterHubHandler<AdminExitPasswordPolicyDto>("ExitPasswordUpdated", policy =>
        {
            _ = CacheExitPasswordHashAsync(policy);
        });

        radmin.RegisterHubHandler<RemoteInputCommandDto>("RemoteInputReceived", input =>
        {
            HandleRemoteInputReceived(input);
        });

        radmin.RegisterHubHandler<SupportStreamQualityDto>("SupportQualityUpdated", quality =>
        {
            _screenShareService.ApplyQualityProfile(quality);
        });

        radmin.RegisterHubHandler<WebSafetyPolicyDto>("WebSafetyPolicyUpdated", webPolicy =>
        {
            _webSafetyMonitor.ApplyPolicy(webPolicy);
            UpdateWebSafetyBanner(webPolicy);
        });

        radmin.RegisterHubHandler<DeviceInfoDto>("DeviceRenamed", renamed =>
        {
            if (_cachedLocalDeviceId == Guid.Empty || renamed.Id == _cachedLocalDeviceId)
            {
                RunOnUiThread(() =>
                {
                    DeviceName = renamed.DeviceName;
                    ServiceStatusMessage = $"Admin đã đặt tên hiển thị cho máy này thành '{renamed.DeviceName}'.";
                });
            }
        });
    }

    private void UpdateWebSafetyBanner(WebSafetyPolicyDto p)
    {
        RunOnUiThread(() =>
        {
            WebSafetyStatusText = !p.MonitoringEnabled
                ? "An toàn duyệt web gia đình: Đang tạm tắt bởi Admin."
                : $"An toàn duyệt web gia đình: Đang bật (Cảnh báo đỏ đen: {(p.GamblingDetectionEnabled ? "BẬT" : "TẮT")} • Quét DNS Cache: {(p.DnsCacheCheckEnabled ? "BẬT" : "TẮT")} • Miền hạn chế riêng: {p.CustomBlockedDomains.Count} — không đọc mật khẩu/cookie).";
        });
    }

    private void HandleRemoteInputReceived(RemoteInputCommandDto input)
    {
        // Bảo vệ kép ở phía Client: CHỈ thực thi chuột/bàn phím khi đang chia sẻ Active + đúng phiên + có thanh cảnh báo đỏ!
        if (!OperatingSystem.IsWindows()) return;
        if (!_screenShareService.IsSharing || _screenShareService.ActiveSupportRequestId != input.SupportRequestId) return;
        if (_activeBannerWindow is null) return;
        if (_cachedLocalDeviceId != Guid.Empty && input.TargetDeviceId != _cachedLocalDeviceId) return;

        try
        {
            ConsentedRemoteInputExecutor.Execute(input);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lỗi thực thi lệnh điều khiển từ xa: {Error}", ex.Message);
        }
    }

    private void WireScreenTimeEvents()
    {
        _screenTimeMonitor.StatusChanged += (_, status) =>
        {
            RunOnUiThread(() =>
            {
                if (!status.IsPolicyEnabled)
                {
                    ScreenTimeUsageText = $"Đã dùng hôm nay: {status.UsedMinutesToday} phút (Chính sách đang tắt)";
                    ScreenTimeUsagePercent = 0;
                }
                else if (status.IsPaused)
                {
                    ScreenTimeUsageText = $"Đã dùng hôm nay: {status.UsedMinutesToday}/{status.DailyLimitMinutes} phút (ĐANG TẠM DỪNG)";
                    ScreenTimeUsagePercent = status.DailyLimitMinutes > 0
                        ? Math.Clamp((status.UsedMinutesToday * 100d) / status.DailyLimitMinutes, 0, 100) : 0;
                }
                else
                {
                    ScreenTimeUsageText = $"Đã dùng hôm nay: {status.UsedMinutesToday}/{status.DailyLimitMinutes} phút • Còn lại: {status.RemainingMinutes} phút";
                    ScreenTimeUsagePercent = status.DailyLimitMinutes > 0
                        ? Math.Clamp((status.UsedMinutesToday * 100d) / status.DailyLimitMinutes, 0, 100) : 0;
                }

                ActiveScheduleText = string.IsNullOrWhiteSpace(status.ActiveScheduleLabel)
                    ? "Không có khung giờ đặc biệt hiện tại."
                    : $"Khung giờ hiện tại: {status.ActiveScheduleLabel}";
            });

            if (_networkService is RadminVpnNetworkService radmin && status.DeviceId != Guid.Empty)
            {
                _ = radmin.InvokeHubAsync("ReportScreenTimeUsage", status);
            }
        };

        _screenTimeMonitor.WarningTriggered += (_, status) =>
            _trayNotifier?.Invoke(
                "Cảnh báo sắp hết giờ học tập / sử dụng",
                $"Còn khoảng {status.RemainingMinutes} phút sử dụng hôm nay. Vui lòng lưu tài liệu đang làm việc!");

        _screenTimeMonitor.LimitReachedTriggered += (_, status) =>
            _trayNotifier?.Invoke(
                "Đã hết thời gian sử dụng hôm nay",
                $"Đã đạt giới hạn {status.DailyLimitMinutes} phút/ngày theo chính sách của Admin. Hãy lưu công việc và nghỉ ngơi (hoặc gửi yêu cầu gia hạn).");
    }

    private async Task HandleNotificationReceivedAsync(NotificationDto notification)
    {
        var localId = await GetLocalDeviceIdAsync();
        if (localId.HasValue && notification.TargetDeviceId != localId.Value)
        {
            return;
        }

        RunOnUiThread(() => Notifications.Insert(0, notification));
        _trayNotifier?.Invoke($"Thông báo từ Admin: {notification.Title}", notification.Message);
    }

    private async Task HandlePolicyUpdatedAsync(PolicyUpdatedEventDto ev)
    {
        var localId = await GetLocalDeviceIdAsync();
        if (!localId.HasValue || ev.DeviceId != localId.Value)
        {
            return;
        }

        // Quy trình 6 bước Administrator Authority:
        // Đã xác thực nguồn gửi -> đồng bộ & áp dụng chính sách -> báo cáo kết quả thực thi về Admin.
        await RefreshPortalDataAsync();

        var report = new PolicyExecutionResultDto(
            localId.Value,
            ev.PolicyType,
            AppliedSuccessfully: true,
            Summary: $"Client đã tự động đồng bộ và áp dụng chính sách {ev.PolicyType} từ Admin lúc {DateTimeOffset.Now:HH:mm:ss}.");

        await _networkService.PostAsync<PolicyExecutionResultDto, PolicyExecutionResultDto>(
            "/api/admin/policies/execution-report", report);

        _trayNotifier?.Invoke("Chính sách quản trị vừa được cập nhật", $"Admin vừa cập nhật chính sách {ev.PolicyType}.");
    }

    private async Task HandleRemoteConfigUpdatedAsync(ClientRemoteConfigDto cfg)
    {
        var localId = await GetLocalDeviceIdAsync();
        if (!localId.HasValue || cfg.DeviceId != localId.Value)
        {
            return;
        }

        RunOnUiThread(() =>
            ServiceStatusMessage = $"Admin ({cfg.UpdatedByAdmin}) đã cập nhật cấu hình từ xa (heartbeat={cfg.HeartbeatIntervalSeconds}s, offlinePolicy={cfg.AllowOfflinePolicyEnforcement}).");
    }

    private async Task HandleSupportSessionUpdatedAsync(SupportRequestDto support)
    {
        var localId = await GetLocalDeviceIdAsync();
        if (!localId.HasValue || support.DeviceId != localId.Value)
        {
            return;
        }

        await RefreshPortalDataAsync();

        if (support.SessionState == SupportSessionState.WaitingClientConsent)
        {
            RunOnUiThread(() =>
                ActiveSupportIndicator = $"Admin đề nghị mở phiên hỗ trợ & điều khiển '{support.Subject}' — đang chờ bạn Chấp thuận hoặc Từ chối.");
            _trayNotifier?.Invoke(
                "Đề nghị hỗ trợ & điều khiển từ xa",
                $"Admin mời mở phiên '{support.Subject}'. Hãy bấm Chấp thuận hoặc Từ chối trên hộp thoại.");

            // Tự động bật hộp thoại Chấp thuận / Từ chối rõ ràng ngay trên màn hình Client (giống UltraViewer)
            if (_promptedConsentRequestIds.Add(support.Id))
            {
                bool? accepted = null;
                RunOnUiThread(() =>
                {
                    var dlg = new SupportConsentDialog(support.Subject, support.Description);
                    dlg.ShowDialog();
                    accepted = dlg.Accepted;
                });

                if (accepted.HasValue)
                {
                    await SubmitSessionConsentAsync(support, accepted.Value);
                }
            }
        }
        else if (support.SessionState is SupportSessionState.EndedByAdmin
                 or SupportSessionState.EndedByClient
                 or SupportSessionState.RejectedByClient)
        {
            StopSharingAndCloseBanner("Phiên hỗ trợ đã kết thúc.");
        }
    }

    private async Task HandleRemoteActionRequestedAsync(RemoteActionBroadcastDto action)
    {
        var localId = await GetLocalDeviceIdAsync();
        if (!localId.HasValue)
        {
            return;
        }

        if (action.TargetDeviceId != Guid.Empty && action.TargetDeviceId != localId.Value)
        {
            return;
        }

        RemoteActionDecisionDto? decision = null;
        RunOnUiThread(() => decision = SafeRemoteActionExecutor.ExecuteAdminCommand(localId.Value, action, _trayNotifier));

        if (decision is not null)
        {
            await _networkService.PostAsync<RemoteActionDecisionDto, RemoteActionDecisionDto>(
                "/api/security/actions/decision", decision);
            RunOnUiThread(() => ServiceStatusMessage = decision.Message);
        }
    }

    public async Task<bool> VerifyAdminPasswordInteractiveAsync(string actionDescription)
    {
        // LUÔN kiểm tra chính sách mật khẩu mới nhất từ Server cục bộ (127.0.0.1) trước tiên
        // để đảm bảo ngay sau khi Admin vừa đặt mật khẩu thì Client áp dụng tức thì (kể cả chưa kết nối SignalR).
        await SyncExitPasswordFromLocalServerAsync();

        var hash = _cachedExitPasswordHash ?? await _secretStore.GetSecretAsync(SecretKeyExitPasswordHash);
        if (string.IsNullOrWhiteSpace(hash))
        {
            return true; // Admin chưa thiết lập mật khẩu khóa thoát app
        }

        string? entered = null;
        bool confirmed = false;

        RunOnUiThread(() =>
        {
            var dlg = new AdminPasswordDialog(actionDescription);
            if (dlg.ShowDialog() == true)
            {
                confirmed = true;
                entered = dlg.EnteredPassword;
            }
        });

        if (!confirmed || string.IsNullOrEmpty(entered))
        {
            return false;
        }

        // Ưu tiên xác thực qua Server cục bộ để ghi AuditLog; nếu mất kết nối vẫn xác thực qua bản băm DPAPI.
        var verified = false;
        var health = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort);
        if (health.IsReachable)
        {
            await EnsureLocalJwtAsync();
            var resp = await _networkService.PostAsync<VerifyExitPasswordRequestDto, VerifyExitPasswordResponseDto>(
                "/api/admin/exit-password/verify",
                new VerifyExitPasswordRequestDto(entered, actionDescription));
            verified = resp.Success && resp.Data?.Verified == true;
        }
        else
        {
            verified = CryptoHelper.VerifySecret(entered.Trim(), hash);
        }

        if (!verified)
        {
            RunOnUiThread(() =>
                System.Windows.MessageBox.Show(
                    "Mật khẩu quản trị không đúng. Không thể thực hiện thao tác này.",
                    "Từ chối quyền — Family Laptop Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning));
        }

        return verified;
    }

    private async Task SyncExitPasswordFromLocalServerAsync()
    {
        try
        {
            var health = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort);
            if (!health.IsReachable) return;

            var resp = await _networkService.GetAsync<AdminExitPasswordPolicyDto>("/api/admin/exit-password/policy");
            if (resp.Success && resp.Data is not null)
            {
                await CacheExitPasswordHashAsync(resp.Data);
            }
        }
        catch
        {
            // Giữ bản băm lưu cục bộ trong DPAPI nếu Server tạm thời không phản hồi.
        }
    }

    public Task RecordClientExitAsync() => _activityMonitor.RecordShutdownOrExitAsync("AdminAuthorizedExit");

    private async Task CacheExitPasswordHashAsync(AdminExitPasswordPolicyDto policy)
    {
        if (policy.IsPasswordConfigured && !string.IsNullOrWhiteSpace(policy.PasswordHash))
        {
            _cachedExitPasswordHash = policy.PasswordHash;
            await _secretStore.SaveSecretAsync(SecretKeyExitPasswordHash, policy.PasswordHash);
            RunOnUiThread(() =>
                ServiceStatusMessage = "Admin đã kích hoạt mật khẩu bảo vệ chống thoát ứng dụng Client.");
        }
    }

    private async Task LoadInitialStateAsync()
    {
        _profile = await _configStore.LoadAsync();
        var cachedPolicies = await _policyCacheStore.LoadAsync();
        _cachedExitPasswordHash = await _secretStore.GetSecretAsync(SecretKeyExitPasswordHash);
        var localId = await GetLocalDeviceIdAsync();

        RunOnUiThread(() =>
        {
            if (!string.IsNullOrWhiteSpace(_profile.AllowedAdminIp))
            {
                AllowedAdminIp = _profile.AllowedAdminIp;
                PairingStatusText = $"Đã cấu hình IP Admin được phép: {_profile.AllowedAdminIp}";
            }

            if (cachedPolicies is not null)
            {
                ApplyPolicySnapshotToUi(cachedPolicies, isOfflineCache: true);
            }
        });

        if (localId.HasValue)
        {
            _cachedLocalDeviceId = localId.Value;
            _screenTimeMonitor.Start(localId.Value, cachedPolicies?.ScreenTimePolicy);

            // Chờ Server cục bộ sẵn sàng (tối đa ~25 giây nếu Client vừa mở song song với Server chạy nền)
            for (var attempt = 0; attempt < 8; attempt++)
            {
                if (await EnsureLocalJwtAsync())
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(3));
            }

            await ConnectLocalRealtimeAsync();
            await RefreshPortalDataAsync();
            _activityMonitor.Start(localId.Value);
            _webSafetyMonitor.PolicyChanged += (_, p) => UpdateWebSafetyBanner(p);
            _webSafetyMonitor.Start(localId.Value);
        }
        else
        {
            // Ngay cả khi chưa bấm "Đăng ký máy Client này", vẫn đồng bộ bản băm mật khẩu thoát app từ Server cục bộ!
            await SyncExitPasswordFromLocalServerAsync();
        }
    }

    private async Task ConnectLocalRealtimeAsync()
    {
        if (_networkService.CurrentState == ConnectionState.Connected)
        {
            return;
        }

        if (!await EnsureLocalJwtAsync())
        {
            return;
        }

        try
        {
            await _networkService.ConnectAsync("127.0.0.1", ServicePort);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Chưa kết nối được SignalR cục bộ: {Error}", ex.Message);
        }
    }

    private async Task SaveAdminConfigAsync()
    {
        var ip = AllowedAdminIp.Trim();
        if (!string.IsNullOrWhiteSpace(ip) && !_vpnDetector.IsValidRadminVpnIpv4(ip) && ip != "127.0.0.1")
        {
            ServiceStatusMessage = "Địa chỉ IP Admin nên thuộc dải Radmin VPN (26.x.x.x) hoặc 127.0.0.1 khi kiểm thử cục bộ.";
            return;
        }

        _profile.AllowedAdminIp = ip;
        _profile.Port = ServicePort;
        await _configStore.SaveAsync(_profile);
        PairingStatusText = string.IsNullOrWhiteSpace(ip)
            ? "Đã xóa giới hạn IP Admin cục bộ."
            : $"Đã lưu IP Admin được phép: {ip}";
        ServiceStatusMessage = "Đã lưu cấu hình Admin an toàn (không chứa mật khẩu hay token).";
    }

    private async Task CheckLocalServerAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort);
            ServiceStatusMessage = $"[{result.DiagnosticCode}] {result.Summary}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RegisterLocalClientAsync()
    {
        IsBusy = true;
        try
        {
            var health = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort);
            if (!health.IsReachable)
            {
                ServiceStatusMessage = $"[{health.DiagnosticCode}] {health.Summary}";
                return;
            }

            var codeResp = await _networkService.PostAsync<CreatePairingCodeRequestDto, PairingCodeResponseDto>(
                "/api/pairing/code",
                new CreatePairingCodeRequestDto(DeviceRole.Client, "Đăng ký Client cục bộ"));

            if (!codeResp.Success || codeResp.Data is null)
            {
                ServiceStatusMessage = $"Không thể khởi tạo đăng ký Client [{codeResp.ErrorCode}]: {codeResp.Message}";
                return;
            }

            var completeResp = await _networkService.PostAsync<CompletePairingRequestDto, CompletePairingResponseDto>(
                "/api/pairing/complete",
                new CompletePairingRequestDto(
                    codeResp.Data.PairingCode,
                    Environment.MachineName,
                    Environment.UserName,
                    Environment.OSVersion.VersionString,
                    LocalVpnIp == "Chưa phát hiện" ? "127.0.0.1" : LocalVpnIp,
                    ServicePort));

            if (!completeResp.Success || completeResp.Data is null)
            {
                ServiceStatusMessage = $"Đăng ký Client thất bại [{completeResp.ErrorCode}]: {completeResp.Message}";
                return;
            }

            await _secretStore.SaveSecretAsync(SecretKeyDeviceId, completeResp.Data.DeviceId.ToString());
            await _secretStore.SaveSecretAsync(SecretKeyDeviceToken, completeResp.Data.DeviceToken);
            if (_networkService is RadminVpnNetworkService radmin)
            {
                radmin.SetAccessToken(completeResp.Data.AccessToken);
            }

            _profile.PairedDeviceId = completeResp.Data.DeviceId;
            _profile.PairedDeviceName = completeResp.Data.DeviceName;
            await _configStore.SaveAsync(_profile);

            _screenTimeMonitor.Start(completeResp.Data.DeviceId, null);
            await ConnectLocalRealtimeAsync();
            await RefreshPortalDataAsync();
            _cachedLocalDeviceId = completeResp.Data.DeviceId;
            _activityMonitor.Start(completeResp.Data.DeviceId);
            _webSafetyMonitor.Start(completeResp.Data.DeviceId);

            PairingStatusText = $"Đã đăng ký Client '{completeResp.Data.DeviceName}' (SignalR thời gian thực sẵn sàng)";
            ServiceStatusMessage = "Đăng ký định danh Client thành công! Chính sách và thông báo sẽ tự đồng bộ theo thời gian thực.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task GeneratePairingCodeAsync()
    {
        IsBusy = true;
        try
        {
            var health = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort);
            if (!health.IsReachable)
            {
                ServiceStatusMessage = $"[{health.DiagnosticCode}] {health.Summary}";
                return;
            }

            var response = await _networkService.PostAsync<CreatePairingCodeRequestDto, PairingCodeResponseDto>(
                "/api/pairing/code",
                new CreatePairingCodeRequestDto(DeviceRole.Admin, "Ghép nối từ Client UI"));

            if (!response.Success || response.Data is null)
            {
                ServiceStatusMessage = $"Không thể tạo mã ghép nối [{response.ErrorCode}]: {response.Message}";
                return;
            }

            GeneratedPairingCode = response.Data.PairingCode;
            PairingCodeExpiryText = $"Hết hạn lúc {response.Data.ExpiresAtUtc.ToLocalTime():HH:mm:ss} (tối đa {response.Data.MaxAttempts} lần nhập sai).";
            ServiceStatusMessage = "Hãy nhập mã này sang phần Settings trên máy Admin Windows 11.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshPortalDataAsync()
    {
        IsBusy = true;
        try
        {
            var tokenReady = await EnsureLocalJwtAsync();
            var deviceId = await GetLocalDeviceIdAsync();
            if (!tokenReady || !deviceId.HasValue)
            {
                var cached = await _policyCacheStore.LoadAsync();
                if (cached is not null)
                {
                    RunOnUiThread(() => ApplyPolicySnapshotToUi(cached, isOfflineCache: true));
                }
                else
                {
                    PolicyBannerText = "Đang hoạt động ngoại tuyến (chưa đồng bộ chính sách từ Server).";
                }
                return;
            }

            var profileResp = await _networkService.GetAsync<DeviceInfoDto>($"/api/devices/{deviceId.Value}/profile");
            if (profileResp.Success && profileResp.Data is not null && !string.IsNullOrWhiteSpace(profileResp.Data.DeviceName))
            {
                RunOnUiThread(() => DeviceName = profileResp.Data.DeviceName);
            }

            var stResp = await _networkService.GetAsync<ScreenTimePolicyDto?>($"/api/policies/screen-time/{deviceId.Value}");
            var appResp = await _networkService.GetAsync<IReadOnlyList<AppPolicyDto>>($"/api/policies/apps/{deviceId.Value}");
            var notifResp = await _networkService.GetAsync<IReadOnlyList<NotificationDto>>("/api/notifications");
            var supportResp = await _networkService.GetAsync<IReadOnlyList<SupportRequestDto>>("/api/support-requests");
            var logsResp = await _networkService.GetAsync<IReadOnlyList<AuditLogDto>>("/api/audit-logs?limit=50");
            var exitPwdResp = await _networkService.GetAsync<AdminExitPasswordPolicyDto>("/api/admin/exit-password/policy");
            if (exitPwdResp.Success && exitPwdResp.Data is not null)
            {
                await CacheExitPasswordHashAsync(exitPwdResp.Data);
            }

            if (stResp.Success && appResp.Success)
            {
                var snapshot = new ClientPolicySnapshotDto(
                    deviceId.Value,
                    stResp.Data,
                    appResp.Data ?? [],
                    DateTimeOffset.UtcNow);
                await _policyCacheStore.SaveAsync(snapshot);
                _screenTimeMonitor.UpdatePolicy(deviceId.Value, stResp.Data);
                RunOnUiThread(() => ApplyPolicySnapshotToUi(snapshot, isOfflineCache: false));
            }
            else
            {
                var cached = await _policyCacheStore.LoadAsync();
                if (cached is not null)
                {
                    RunOnUiThread(() => ApplyPolicySnapshotToUi(cached, isOfflineCache: true));
                }
            }

            RunOnUiThread(() =>
            {
                if (notifResp.Success && notifResp.Data is not null)
                {
                    Notifications.Clear();
                    foreach (var n in notifResp.Data) Notifications.Add(n);
                }

                if (supportResp.Success && supportResp.Data is not null)
                {
                    SupportRequests.Clear();
                    foreach (var r in supportResp.Data) SupportRequests.Add(r);
                }

                if (logsResp.Success && logsResp.Data is not null)
                {
                    AuditLogs.Clear();
                    foreach (var l in logsResp.Data) AuditLogs.Add(l);
                }
            });
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SubmitSupportRequestAsync()
    {
        if (string.IsNullOrWhiteSpace(SupportSubject) || string.IsNullOrWhiteSpace(SupportDescription))
        {
            SupportStatusMessage = "Vui lòng nhập đầy đủ tiêu đề và nội dung cần hỗ trợ.";
            return;
        }

        IsBusy = true;
        try
        {
            if (!await EnsureLocalJwtAsync())
            {
                SupportStatusMessage = "Không kết nối được Server cục bộ hoặc thiết bị chưa ghép nối.";
                return;
            }

            var response = await _networkService.PostAsync<CreateSupportRequestDto, SupportRequestDto>(
                "/api/support-requests",
                new CreateSupportRequestDto(SupportSubject.Trim(), SupportDescription.Trim()));

            if (!response.Success || response.Data is null)
            {
                SupportStatusMessage = $"Gửi thất bại [{response.ErrorCode}]: {response.Message}";
                return;
            }

            RunOnUiThread(() =>
            {
                SupportRequests.Insert(0, response.Data);
                SupportSubject = string.Empty;
                SupportDescription = string.Empty;
            });
            SupportStatusMessage = "Đã gửi yêu cầu hỗ trợ kỹ thuật thành công.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CancelSupportRequestAsync(SupportRequestDto? request)
    {
        if (request is null || request.Status == SupportRequestStatus.Cancelled) return;
        IsBusy = true;
        try
        {
            if (!await EnsureLocalJwtAsync()) { SupportStatusMessage = "Chưa kết nối Server cục bộ."; return; }
            var response = await _networkService.PostAsync<object, SupportRequestDto>(
                $"/api/support-requests/{request.Id}/cancel", new { });
            SupportStatusMessage = response.Success ? "Đã hủy yêu cầu hỗ trợ." : $"Không thể hủy yêu cầu: {response.Message}";
            await RefreshPortalDataAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task SubmitSessionConsentAsync(SupportRequestDto? request, bool accepted)
    {
        if (request is null) return;
        IsBusy = true;
        try
        {
            if (!await EnsureLocalJwtAsync()) { SupportStatusMessage = "Chưa kết nối Server cục bộ."; return; }
            var response = await _networkService.PostAsync<SupportSessionConsentDto, SupportRequestDto>(
                $"/api/support-requests/{request.Id}/consent",
                new SupportSessionConsentDto(accepted, accepted ? "Người dùng Client đồng ý chia sẻ màn hình." : "Người dùng Client từ chối."));

            SupportStatusMessage = response.Success ? response.Message : $"Thất bại: {response.Message}";

            if (response.Success && accepted && response.Data is { SessionState: SupportSessionState.Active } activeSession)
            {
                await ConnectLocalRealtimeAsync();
                StartConsentedSharingWithBanner(activeSession);
            }
            else if (!accepted)
            {
                StopSharingAndCloseBanner("Đã từ chối phiên hỗ trợ.");
            }

            await RefreshPortalDataAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task EndSupportSessionAsync(SupportRequestDto? request)
    {
        if (request is null) return;
        StopSharingAndCloseBanner("Đã kết thúc phiên hỗ trợ bởi người dùng Client.");

        IsBusy = true;
        try
        {
            if (!await EnsureLocalJwtAsync()) { SupportStatusMessage = "Chưa kết nối Server cục bộ."; return; }
            var response = await _networkService.PostAsync<object, SupportRequestDto>(
                $"/api/support-requests/{request.Id}/end-session", new { });
            SupportStatusMessage = response.Success ? response.Message : $"Thất bại: {response.Message}";
            await RefreshPortalDataAsync();
        }
        finally { IsBusy = false; }
    }

    private void StartConsentedSharingWithBanner(SupportRequestDto activeSession)
    {
        if (_networkService is not RadminVpnNetworkService radmin)
        {
            return;
        }

        // Tự động làm mới JWT cục bộ cho Client mỗi khi token hết hạn hoặc sau khi Server vừa khởi động lại!
        radmin.SetTokenRefreshHandler(RefreshLocalAccessTokenAsync);

        RunOnUiThread(() =>
        {
            _activeBannerWindow?.Close();
            _activeBannerWindow = new ActiveSupportBannerWindow(
                activeSession.Subject,
                onEndRequested: () => _ = EndSupportSessionAsync(activeSession));
            _activeBannerWindow.Show();

            ActiveSupportIndicator = $"● ĐANG CHIA SẺ & CHO PHÉP ADMIN ĐIỀU KHIỂN: '{activeSession.Subject}' (Bấm 'KẾT THÚC PHIÊN NGAY' bất kỳ lúc nào)";
        });

        _screenShareService.StartConsentedSharing(
            activeSession,
            radmin,
            ensureConnected: ConnectLocalRealtimeAsync,
            onError: err => StopSharingAndCloseBanner($"Đã dừng chia sẻ màn hình: {err}"));
    }

    private void StopSharingAndCloseBanner(string message)
    {
        _screenShareService.StopSharing();
        RunOnUiThread(() =>
        {
            if (_activeBannerWindow is not null)
            {
                var win = _activeBannerWindow;
                _activeBannerWindow = null;
                win.Close();
            }
            ActiveSupportIndicator = message;
        });
    }

    private async Task UnpairLocallyAsync()
    {
        if (!await VerifyAdminPasswordInteractiveAsync("Ngắt ghép nối cục bộ"))
        {
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            "Bạn có chắc chắn muốn ngắt ghép nối cục bộ? Token thiết bị lưu trên máy này sẽ bị xóa khỏi Windows DPAPI.",
            "Xác nhận ngắt ghép nối",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            StopSharingAndCloseBanner("Không có phiên hỗ trợ nào đang hoạt động.");
            await _networkService.DisconnectAsync();
            await _secretStore.DeleteSecretAsync(SecretKeyDeviceId);
            await _secretStore.DeleteSecretAsync(SecretKeyDeviceToken);
            _configStore.Clear();
            _policyCacheStore.Clear();
            _profile = new SavedConnectionProfile();

            if (_networkService is RadminVpnNetworkService radmin)
            {
                radmin.SetAccessToken(null);
            }

            RunOnUiThread(() =>
            {
                AllowedAdminIp = string.Empty;
                GeneratedPairingCode = "—";
                PairingCodeExpiryText = string.Empty;
                PairingStatusText = "Đã ngắt ghép nối cục bộ.";
                AppPolicies.Clear();
                ScheduleRules.Clear();
                Notifications.Clear();
                SupportRequests.Clear();
                AuditLogs.Clear();
                ScreenTimeSummary = "Chưa có chính sách thời gian sử dụng được áp dụng.";
                PolicyBannerText = "Đã xóa cache chính sách và thông tin ghép nối.";
                ServiceStatusMessage = "Đã hoàn tất quy trình ngắt ghép nối cục bộ.";
            });
        }
        finally { IsBusy = false; }
    }

    private void ApplyPolicySnapshotToUi(ClientPolicySnapshotDto snapshot, bool isOfflineCache)
    {
        var timeText = snapshot.CachedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
        PolicyBannerText = isOfflineCache
            ? $"Đang mất kết nối — hiển thị bản lưu gần nhất lúc {timeText}"
            : $"Đã đồng bộ trực tiếp lúc {timeText}";

        ScheduleRules.Clear();
        if (snapshot.ScreenTimePolicy is { } st)
        {
            ScreenTimeSummary = !st.IsEnabled
                ? "Chính sách thời gian sử dụng hiện đang TẮT."
                : st.IsPaused
                    ? $"Đang TẠM DỪNG (giới hạn mặc định: {st.DailyLimitMinutes} phút/ngày)."
                    : $"Giới hạn: {st.DailyLimitMinutes} phút/ngày • Cảnh báo trước {st.WarningBeforeMinutes} phút.";

            if (st.Rules is not null)
            {
                foreach (var rule in st.Rules) ScheduleRules.Add(rule);
            }
        }
        else
        {
            ScreenTimeSummary = "Chưa có chính sách thời gian sử dụng được áp dụng.";
        }

        AppPolicies.Clear();
        foreach (var app in snapshot.AppPolicies)
        {
            AppPolicies.Add(app);
        }
    }

    private async Task<Guid?> GetLocalDeviceIdAsync()
    {
        var idText = await _secretStore.GetSecretAsync(SecretKeyDeviceId);
        return Guid.TryParse(idText, out var id) ? id : null;
    }

    private async Task<bool> EnsureLocalJwtAsync()
    {
        var token = await RefreshLocalAccessTokenAsync(CancellationToken.None);
        return !string.IsNullOrWhiteSpace(token);
    }

    private async Task<string?> RefreshLocalAccessTokenAsync(CancellationToken cancellationToken)
    {
        var deviceId = await GetLocalDeviceIdAsync();
        var deviceToken = await _secretStore.GetSecretAsync(SecretKeyDeviceToken, cancellationToken);
        if (!deviceId.HasValue || string.IsNullOrWhiteSpace(deviceToken)) return null;

        var health = await _networkService.TestConnectionAsync("127.0.0.1", ServicePort, cancellationToken);
        if (!health.IsReachable) return null;

        var tokenResp = await _networkService.PostAsync<TokenRequestDto, TokenResponseDto>(
            "/api/auth/token",
            new TokenRequestDto(deviceId.Value, deviceToken, LocalVpnIp == "Chưa phát hiện" ? null : LocalVpnIp),
            cancellationToken);

        if (!tokenResp.Success || string.IsNullOrWhiteSpace(tokenResp.Data?.AccessToken)) return null;

        if (_networkService is RadminVpnNetworkService radmin)
        {
            radmin.SetAccessToken(tokenResp.Data.AccessToken);
        }

        return tokenResp.Data.AccessToken;
    }

    private void ApplyThemePreset(ClientThemePreset? preset)
    {
        if (preset is null) return;
        _themeService.ApplyPreset(preset);
        SyncThemeUiLabels();
        ThemeFeedbackText = $"Đã chuyển tone màu: {preset.DisplayName}";
    }

    private void ApplyCustomHexTheme()
    {
        if (_themeService.TryApplyCustomHex(CustomAccentHex, _themeService.IsDarkMode, out var normalized))
        {
            SyncThemeUiLabels();
            ThemeFeedbackText = $"Đã áp dụng mã màu tùy chỉnh {normalized}";
        }
        else
        {
            ThemeFeedbackText = "Mã màu chưa hợp lệ — nhập dạng #RRGGBB (ví dụ #0EA5E9).";
        }
    }

    private void ToggleThemeDarkMode()
    {
        _themeService.ToggleDarkMode();
        SyncThemeUiLabels();
        ThemeFeedbackText = _themeService.IsDarkMode ? "Đã bật chế độ nền Tối." : "Đã bật chế độ nền Sáng.";
    }

    private void SyncThemeUiLabels()
    {
        CustomAccentHex = _themeService.CurrentAccentHex;
        ThemeModeLabel = _themeService.IsDarkMode ? "Nền Sáng" : "Nền Tối";
        CurrentThemeBadge = $"{_themeService.CurrentThemeName} • {(_themeService.IsDarkMode ? "Tối" : "Sáng")}";
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }
}

public sealed class RelayCommand<T>(Action<T?> execute, Func<T?, bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke((T?)parameter) ?? true;
    public void Execute(object? parameter) => execute((T?)parameter);
}
