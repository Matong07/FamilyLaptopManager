using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using FamilyLaptopManager.Admin.Models;
using FamilyLaptopManager.Admin.Services;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Network;
using FamilyLaptopManager.Shared.Reporting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Admin.ViewModels;

/// <summary>
/// ViewModel chính của ứng dụng Admin (Windows 11) — v1.1.0.
/// Bổ sung biểu đồ lịch sử CPU/RAM thực tế, trình sửa lịch sử dụng theo ngày trong tuần,
/// chọn phân loại ứng dụng, lọc nhật ký, cấu hình Client từ xa (Admin Authority)
/// và trình xem chia sẻ màn hình hỗ trợ có chấp thuận từ Client.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject
{
    private const string SecretKeyDeviceId = "admin.paired.device_id";
    private const string SecretKeyDeviceToken = "admin.paired.device_token";

    private readonly IVpnInterfaceDetector _vpnDetector;
    private readonly INetworkService _networkService;
    private readonly ISecretStore _secretStore;
    private readonly ConnectionConfigStore _configStore;
    private readonly ThemeService _themeService;
    private readonly NetworkOptions _networkOptions;
    private readonly ILogger<MainWindowViewModel> _logger;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly DispatcherTimer _autoExportTxtTimer;
    private readonly string _defaultTxtReportPath;

    private NavigationItem _selectedItem;
    private string _radminStatusText = "Đang kiểm tra...";
    private string _localVpnIp = "Chưa phát hiện";
    private string _themeButtonLabel = "Giao diện Sáng (Đỏ Trắng)";
    private DateTimeOffset _lastCheckedUtc = DateTimeOffset.UtcNow;

    // Settings / Radmin VPN state
    private string _clientVpnIp = string.Empty;
    private string _servicePortText = "5443";
    private string _pairingCodeInput = string.Empty;
    private string _connectionStateText = "Disconnected";
    private string _diagnosticMessage = "Chưa kiểm tra kết nối.";
    private string _pairedDeviceSummary = "Chưa ghép nối thiết bị nào.";
    private string _lastHeartbeatDisplay = "—";
    private bool _isBusy;

    // Remote Client Config (Admin Authority)
    private string _remoteHeartbeatSecondsText = "15";
    private string _remoteTelemetrySecondsText = "30";
    private bool _remoteOfflinePolicyEnabled = true;
    private bool _remoteAutoNotifyEnabled = true;
    private string _remoteConfigStatusMessage = string.Empty;

    // OTA In-App Update over Radmin VPN (v1.2.0)
    private string _clientServerVersionText = "Chưa kiểm tra";
    private string _stagedUpdateSummary = "Chưa có gói cập nhật nào đang chờ trên Client.";
    private string _selectedUpdateZipPath = string.Empty;
    private string _selectedUpdateVersion = "1.2.0";
    private string _selectedUpdateSha256 = "—";
    private string _selectedUpdateNotes = string.Empty;
    private string _updateStatusMessage = string.Empty;

    // Dashboard / Telemetry & Charts
    private string _remoteDeviceName = "Chưa có dữ liệu trực tiếp";
    private string _remoteOsInfo = "—";
    private string _remoteUser = "—";
    private double _cpuPercent;
    private double _ramUsedMb;
    private double _ramTotalMb;
    private double _diskFreeGb;
    private double _diskTotalGb;
    private string _batteryText = "—";
    private string _uptimeText = "—";
    private string _telemetryCapturedAtText = "Chưa đồng bộ (kết nối Client để lấy số liệu thực)";
    private string _dashboardStatusMessage = string.Empty;
    private string _clientUsageLiveText = "Chưa nhận thống kê thời gian sử dụng hôm nay từ Client.";
    private string _realtimeFeedText = "Chưa có sự kiện thực thi mới từ Client.";
    private bool _autoRefreshEnabled;
    private PointCollection _cpuChartPoints = new();
    private PointCollection _ramChartPoints = new();
    private string _chartSampleInfo = "0 mẫu lịch sử";

    // Security & Devices
    private string _firewallStatus = "Chưa kiểm tra";
    private string _defenderStatus = "Chưa kiểm tra";
    private string _updateStatus = "Chưa kiểm tra";
    private string _securityNotes = string.Empty;
    private string _securityCheckedAtText = "—";
    private string _adminActionMessage = string.Empty;
    private DeviceInfoDto? _selectedDevice;
    private string _renameDeviceNameInput = string.Empty;

    // Screen Time & Weekly Schedule
    private bool _screenTimeEnabled = true;
    private string _dailyLimitMinutesText = "120";
    private string _warningMinutesText = "15";
    private string _policyStatusMessage = string.Empty;
    private DayOfWeek _newRuleDay = DayOfWeek.Monday;
    private string _newRuleStartText = "19:00";
    private string _newRuleEndText = "21:00";
    private string _newRuleLabel = "Giờ học tập";
    private bool _newRuleIsStudy = true;
    private DailyScheduleRuleDto? _selectedScheduleRule;

    // Applications
    private AppPolicyDto? _selectedAppPolicy;
    private AppCategory _selectedAppCategory = AppCategory.Study;

    // Notifications & Consented Support Viewer
    private string _notificationTitle = string.Empty;
    private string _notificationMessage = string.Empty;
    private string _supportPanelMessage = string.Empty;
    private SupportRequestDto? _selectedSupportRequest;
    private ImageSource? _supportScreenImage;
    private string _supportViewerStatus = "Chưa có phiên chia sẻ màn hình đang hoạt động (chỉ hiển thị khi Client bấm Chấp thuận).";
    private Guid? _activeSupportRequestId;
    private Guid? _activeSupportDeviceId;
    private bool _remoteControlInputEnabled = true;
    private bool _hasActiveSupportSession;
    private Views.RemoteControlWindow? _remoteControlWindow;
    private string _selectedStreamQualityPreset = "Mượt chuẩn (20 FPS • 960px)";
    private BitmapImage? _pendingSupportFrame;
    private int _renderScheduled;
    private readonly Queue<long> _recentFrameTicks = new();
    private readonly object _fpsLock = new();

    // Activity Log Filters
    private string _logEventFilter = "Tất cả";
    private string _logStatusFilter = "Tất cả";
    private int _logDaysFilter = 7;

    // v1.3.0 Usage Report & Admin Exit Password
    private int _reportDaysFilter = 7;
    private string _usageReportHeadline = "Chưa tải báo cáo sử dụng.";
    private string _newExitPasswordInput = string.Empty;
    private string _exitPasswordStatusMessage = "Đặt mật khẩu để ngăn tắt ứng dụng Client mà chưa có quyền Admin.";

    // v1.6.0 Web Safety & Browsing History
    private int _webDaysFilter = 7;
    private string _webSearchFilter = string.Empty;
    private bool _webOnlyFlaggedFilter;
    private string _webSafetyHeadline = "Chưa tải dữ liệu An toàn Web — bấm 'Tải dữ liệu' để kiểm tra lịch sử duyệt web & cảnh báo đỏ đen.";
    private bool _webMonitoringEnabled = true;
    private bool _webGamblingDetectionEnabled = true;
    private bool _webDnsCacheCheckEnabled = true;
    private bool _webBlockWithHostsEnabled;
    private string _webBlockedDomainsText = string.Empty;
    private string _webCustomKeywordsText = string.Empty;
    private string _webPolicyStatusMessage = "Chính sách An toàn Web áp dụng minh bạch trên Client (không đọc mật khẩu/cookie).";

    // v1.7.0 Consolidated .txt Report Export
    private bool _autoExportTxtEnabled = true;
    private string _txtReportStatusMessage = string.Empty;

    private SavedConnectionProfile _profile = new();

    public MainWindowViewModel(
        IVpnInterfaceDetector vpnDetector,
        INetworkService networkService,
        ISecretStore secretStore,
        ConnectionConfigStore configStore,
        ThemeService themeService,
        IOptions<NetworkOptions> networkOptions,
        ILogger<MainWindowViewModel> logger)
    {
        _vpnDetector = vpnDetector;
        _networkService = networkService;
        _secretStore = secretStore;
        _configStore = configStore;
        _themeService = themeService;
        _networkOptions = networkOptions.Value;
        _logger = logger;

        NavigationItems = new ObservableCollection<NavigationItem>
        {
            new("dashboard", "Dashboard", "v1.6 ✓", "Thông số phần cứng thực tế, biểu đồ lịch sử CPU/RAM và thời gian sử dụng."),
            new("report", "Usage Report", "v1.6 ✓", "Lịch sử mở/tắt máy, tổng giờ sử dụng, ứng dụng đã mở và tệp đã tải xuống."),
            new("websafety", "Web Safety", "v1.6 ✓", "Lịch sử duyệt web minh bạch, phát hiện web đỏ đen (trình duyệt + DNS Cache) & danh sách chặn."),
            new("devices", "Devices", "v1.6 ✓", "Danh sách thiết bị ghép nối, xoay vòng token, thu hồi và khôi phục quyền."),
            new("screentime", "Screen Time", "v1.6 ✓", "Giới hạn phút/ngày, lịch khung giờ theo ngày trong tuần, gia hạn & tạm dừng."),
            new("applications", "Applications", "v1.6 ✓", "Quét ứng dụng đã cài, cảnh báo phần mềm mới, phân loại học tập/giải trí và hạn chế."),
            new("security", "Security", "v1.6 ✓", "Firewall/Defender/Update, lệnh Lock/Restart/Shutdown trực tiếp và mật khẩu chống tắt app."),
            new("notifications", "Notifications", "v1.6 ✓", "Thông báo văn bản và điều khiển từ xa (giống UltraViewer, bắt buộc Client chấp thuận)."),
            new("logs", "Activity Logs", "v1.6 ✓", "Nhật ký quản trị hỗ trợ lọc theo ngày, loại sự kiện và trạng thái."),
            new("settings", "Settings", "v1.6 ✓", "Cấu hình IP Radmin VPN, ghép nối, SignalR, cấu hình từ xa và tự cập nhật OTA.")
        };

        PairedDevices = new ObservableCollection<DeviceInfoDto>();
        AuditLogs = new ObservableCollection<AuditLogDto>();
        AppPolicies = new ObservableCollection<AppPolicyDto>();
        ScheduleRules = new ObservableCollection<DailyScheduleRuleDto>();
        SupportRequests = new ObservableCollection<SupportRequestDto>();
        DeviceSessions = new ObservableCollection<DeviceSessionRecordDto>();
        AppUsageHistory = new ObservableCollection<AppUsageRecordDto>();
        DownloadHistory = new ObservableCollection<DownloadActivityRecordDto>();
        WebGamblingAlerts = new ObservableCollection<WebVisitRecordDto>();
        WebRecentVisits = new ObservableCollection<WebVisitRecordDto>();

        DaysOfWeek = Enum.GetValues<DayOfWeek>();
        AppCategories = Enum.GetValues<AppCategory>();
        LogEventFilterOptions = ["Tất cả", .. Enum.GetNames<AuditEventType>()];
        LogStatusFilterOptions = ["Tất cả", .. Enum.GetNames<AuditStatus>()];
        LogDayOptions = [1, 7, 30, 90];
        StreamQualityPresets =
        [
            "Siêu mượt (24 FPS • 854px)",
            "Mượt chuẩn (20 FPS • 960px)",
            "Cân bằng (15 FPS • 1152px)",
            "Sắc nét (10 FPS • 1280px)"
        ];

        _selectedItem = NavigationItems[0];
        _servicePortText = _networkOptions.Port.ToString();
        _clientVpnIp = _networkOptions.TargetHost;

        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        RefreshNetworkCommand = new RelayCommand(RefreshNetworkInfo);
        TestConnectionCommand = new RelayCommand(async () => await TestConnectionAsync(), () => !IsBusy);
        PairDeviceCommand = new RelayCommand(async () => await PairDeviceAsync(), () => !IsBusy);
        ConnectCommand = new RelayCommand(async () => await ConnectAsync(), () => !IsBusy);
        DisconnectCommand = new RelayCommand(async () => await DisconnectAsync(), () => !IsBusy);
        ClearPairingCommand = new RelayCommand(async () => await ClearPairingAsync(), () => !IsBusy);
        SaveRemoteClientConfigCommand = new RelayCommand(async () => await SaveRemoteClientConfigAsync(), () => !IsBusy);
        CheckUpdateStatusCommand = new RelayCommand(async () => await RefreshUpdateStatusAsync(), () => !IsBusy);
        BrowseUpdateZipCommand = new RelayCommand(async () => await BrowseUpdateZipAsync(), () => !IsBusy);
        UploadUpdatePackageCommand = new RelayCommand(async () => await UploadUpdatePackageAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedUpdateZipPath));
        ApplyStagedUpdateCommand = new RelayCommand(async () => await ApplyStagedUpdateAsync(), () => !IsBusy);
        CancelStagedUpdateCommand = new RelayCommand(async () => await CancelStagedUpdateAsync(), () => !IsBusy);

        RefreshDashboardCommand = new RelayCommand(async () => await RefreshDashboardAsync(), () => !IsBusy);
        RefreshDevicesCommand = new RelayCommand(async () => await RefreshDevicesAsync(), () => !IsBusy);
        RenameSelectedDeviceCommand = new RelayCommand(async () => await RenameSelectedDeviceAsync(), () => !IsBusy && SelectedDevice is not null && !string.IsNullOrWhiteSpace(RenameDeviceNameInput));
        RotateSelectedTokenCommand = new RelayCommand(async () => await RotateSelectedTokenAsync(), () => !IsBusy && SelectedDevice is not null);
        RevokeSelectedDeviceCommand = new RelayCommand(async () => await RevokeSelectedDeviceAsync(), () => !IsBusy && SelectedDevice is not null);
        RestoreSelectedDeviceCommand = new RelayCommand(async () => await RestoreSelectedDeviceAsync(), () => !IsBusy && SelectedDevice is not null);

        RefreshSecurityCommand = new RelayCommand(async () => await RefreshSecurityAsync(), () => !IsBusy);
        RequestDefenderScanCommand = new RelayCommand(async () => await RequestRemoteActionAsync(RemoteActionType.DefenderQuickScan), () => !IsBusy);
        RequestWindowsUpdateCommand = new RelayCommand(async () => await RequestRemoteActionAsync(RemoteActionType.CheckWindowsUpdate), () => !IsBusy);
        RequestLockScreenCommand = new RelayCommand(async () => await RequestRemoteActionAsync(RemoteActionType.LockScreen), () => !IsBusy);
        RequestRestartCommand = new RelayCommand(async () => await RequestRemoteActionAsync(RemoteActionType.Restart), () => !IsBusy);
        RequestShutdownCommand = new RelayCommand(async () => await RequestRemoteActionAsync(RemoteActionType.Shutdown), () => !IsBusy);
        SetExitPasswordCommand = new RelayCommand(async () => await SetAdminExitPasswordAsync(), () => !IsBusy);
        RefreshUsageReportCommand = new RelayCommand(async () => await RefreshUsageReportAsync(), () => !IsBusy);
        RefreshWebSafetyCommand = new RelayCommand(async () => await RefreshWebSafetyAsync(), () => !IsBusy);
        SaveWebSafetyPolicyCommand = new RelayCommand(async () => await SaveWebSafetyPolicyAsync(), () => !IsBusy);
        ExportAndOpenTxtReportCommand = new RelayCommand(async () => await ExportConsolidatedTxtAsync(openAfterSave: true), () => !IsBusy);
        SaveTxtReportAsCommand = new RelayCommand(async () => await SaveTxtReportAsAsync(), () => !IsBusy);

        RefreshAuditLogsCommand = new RelayCommand(async () => await RefreshAuditLogsAsync(), () => !IsBusy);

        SaveScreenTimePolicyCommand = new RelayCommand(async () => await SaveScreenTimePolicyAsync(), () => !IsBusy);
        PauseScreenTimeCommand = new RelayCommand(async () => await PauseOrResumePolicyAsync(true), () => !IsBusy);
        ResumeScreenTimeCommand = new RelayCommand(async () => await PauseOrResumePolicyAsync(false), () => !IsBusy);
        ExtendScreenTimeCommand = new RelayCommand(async () => await ExtendScreenTimeAsync(30), () => !IsBusy);
        AddScheduleRuleCommand = new RelayCommand(AddScheduleRule);
        RemoveScheduleRuleCommand = new RelayCommand(RemoveSelectedScheduleRule, () => SelectedScheduleRule is not null);

        ScanAppsCommand = new RelayCommand(async () => await ScanAppsAsync(), () => !IsBusy);
        ToggleAppRestrictCommand = new RelayCommand(async () => await UpdateSelectedAppAsync(toggleRestrict: true), () => !IsBusy && SelectedAppPolicy is not null);
        ApplyAppCategoryCommand = new RelayCommand(async () => await UpdateSelectedAppAsync(toggleRestrict: false), () => !IsBusy && SelectedAppPolicy is not null);

        SendNotificationCommand = new RelayCommand(async () => await SendNotificationAsync(), () => !IsBusy);
        RefreshSupportRequestsCommand = new RelayCommand(async () => await RefreshSupportRequestsAsync(), () => !IsBusy);
        InviteRemoteControlCommand = new RelayCommand(async () => await InviteRemoteControlAsync(), () => !IsBusy);
        RequestSupportSessionCommand = new RelayCommand(async () => await RequestSupportSessionAsync(), () => !IsBusy && SelectedSupportRequest is not null);
        EndSupportSessionCommand = new RelayCommand(async () => await EndSupportSessionAsync(), () => !IsBusy && (SelectedSupportRequest is not null || HasActiveSupportSession));
        OpenRemoteControlWindowCommand = new RelayCommand(OpenRemoteControlWindow, () => HasActiveSupportSession || SupportScreenImage is not null);

        var docsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "FamilyLaptopManager");
        Directory.CreateDirectory(docsDir);
        _defaultTxtReportPath = Path.Combine(docsDir, "NhatKy_SuDung_Client.txt");
        _txtReportStatusMessage = $"File nhật ký tự động: {_defaultTxtReportPath}";

        _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshEnabled && !IsBusy && IsDashboardSelected)
            {
                await RefreshDashboardAsync();
            }
        };

        _autoExportTxtTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _autoExportTxtTimer.Tick += async (_, _) =>
        {
            if (AutoExportTxtEnabled && !IsBusy)
            {
                await ExportConsolidatedTxtAsync(openAfterSave: false, silent: true);
            }
        };
        _autoExportTxtTimer.Start();

        WireRealtimeEvents();
        RefreshNetworkInfo();
        _ = InitializeOnStartupAsync();
    }

    public ObservableCollection<NavigationItem> NavigationItems { get; }
    public ObservableCollection<DeviceInfoDto> PairedDevices { get; }
    public ObservableCollection<AuditLogDto> AuditLogs { get; }
    public ObservableCollection<AppPolicyDto> AppPolicies { get; }
    public ObservableCollection<DailyScheduleRuleDto> ScheduleRules { get; }
    public ObservableCollection<SupportRequestDto> SupportRequests { get; }
    public ObservableCollection<DeviceSessionRecordDto> DeviceSessions { get; }
    public ObservableCollection<AppUsageRecordDto> AppUsageHistory { get; }
    public ObservableCollection<DownloadActivityRecordDto> DownloadHistory { get; }
    public ObservableCollection<WebVisitRecordDto> WebGamblingAlerts { get; }
    public ObservableCollection<WebVisitRecordDto> WebRecentVisits { get; }

    public IReadOnlyList<DayOfWeek> DaysOfWeek { get; }
    public IReadOnlyList<AppCategory> AppCategories { get; }
    public IReadOnlyList<string> LogEventFilterOptions { get; }
    public IReadOnlyList<string> LogStatusFilterOptions { get; }
    public IReadOnlyList<int> LogDayOptions { get; }
    public IReadOnlyList<string> StreamQualityPresets { get; }

    public NavigationItem SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                OnPropertyChanged(nameof(IsDashboardSelected));
                OnPropertyChanged(nameof(IsReportSelected));
                OnPropertyChanged(nameof(IsWebSafetySelected));
                OnPropertyChanged(nameof(IsDevicesSelected));
                OnPropertyChanged(nameof(IsScreenTimeSelected));
                OnPropertyChanged(nameof(IsApplicationsSelected));
                OnPropertyChanged(nameof(IsSecuritySelected));
                OnPropertyChanged(nameof(IsNotificationsSelected));
                OnPropertyChanged(nameof(IsLogsSelected));
                OnPropertyChanged(nameof(IsSettingsSelected));
            }
        }
    }

    public bool IsDashboardSelected => SelectedItem.Key == "dashboard";
    public bool IsReportSelected => SelectedItem.Key == "report";
    public bool IsWebSafetySelected => SelectedItem.Key == "websafety";
    public bool IsDevicesSelected => SelectedItem.Key == "devices";
    public bool IsScreenTimeSelected => SelectedItem.Key == "screentime";
    public bool IsApplicationsSelected => SelectedItem.Key == "applications";
    public bool IsSecuritySelected => SelectedItem.Key == "security";
    public bool IsNotificationsSelected => SelectedItem.Key == "notifications";
    public bool IsLogsSelected => SelectedItem.Key == "logs";
    public bool IsSettingsSelected => SelectedItem.Key == "settings";

    public string TransportModeLabel => _networkOptions.TransportMode.ToString();
    public int ConfiguredPort => TryParsePort(out var p) ? p : _networkOptions.Port;
    public string RequireHttpsLabel => _networkOptions.RequireHttps ? "Bắt buộc HTTPS/TLS" : "HTTP (không khuyến nghị)";

    public string RadminStatusText { get => _radminStatusText; private set => SetProperty(ref _radminStatusText, value); }
    public string LocalVpnIp { get => _localVpnIp; private set => SetProperty(ref _localVpnIp, value); }
    public string ThemeButtonLabel { get => _themeButtonLabel; private set => SetProperty(ref _themeButtonLabel, value); }
    public DateTimeOffset LastCheckedUtc
    {
        get => _lastCheckedUtc;
        private set { if (SetProperty(ref _lastCheckedUtc, value)) OnPropertyChanged(nameof(LastCheckedDisplay)); }
    }
    public string LastCheckedDisplay => LastCheckedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");

    public string ClientVpnIp { get => _clientVpnIp; set => SetProperty(ref _clientVpnIp, value); }
    public string ServicePortText
    {
        get => _servicePortText;
        set { if (SetProperty(ref _servicePortText, value)) OnPropertyChanged(nameof(ConfiguredPort)); }
    }
    public string PairingCodeInput { get => _pairingCodeInput; set => SetProperty(ref _pairingCodeInput, value); }
    public string ConnectionStateText { get => _connectionStateText; private set => SetProperty(ref _connectionStateText, value); }
    public string DiagnosticMessage { get => _diagnosticMessage; private set => SetProperty(ref _diagnosticMessage, value); }
    public string PairedDeviceSummary { get => _pairedDeviceSummary; private set => SetProperty(ref _pairedDeviceSummary, value); }
    public string LastHeartbeatDisplay { get => _lastHeartbeatDisplay; private set => SetProperty(ref _lastHeartbeatDisplay, value); }

    public string RemoteHeartbeatSecondsText { get => _remoteHeartbeatSecondsText; set => SetProperty(ref _remoteHeartbeatSecondsText, value); }
    public string RemoteTelemetrySecondsText { get => _remoteTelemetrySecondsText; set => SetProperty(ref _remoteTelemetrySecondsText, value); }
    public bool RemoteOfflinePolicyEnabled { get => _remoteOfflinePolicyEnabled; set => SetProperty(ref _remoteOfflinePolicyEnabled, value); }
    public bool RemoteAutoNotifyEnabled { get => _remoteAutoNotifyEnabled; set => SetProperty(ref _remoteAutoNotifyEnabled, value); }
    public string RemoteConfigStatusMessage { get => _remoteConfigStatusMessage; private set => SetProperty(ref _remoteConfigStatusMessage, value); }

    public string ClientServerVersionText { get => _clientServerVersionText; private set => SetProperty(ref _clientServerVersionText, value); }
    public string StagedUpdateSummary { get => _stagedUpdateSummary; private set => SetProperty(ref _stagedUpdateSummary, value); }
    public string SelectedUpdateZipPath
    {
        get => _selectedUpdateZipPath;
        set { if (SetProperty(ref _selectedUpdateZipPath, value)) CommandManager.InvalidateRequerySuggested(); }
    }
    public string SelectedUpdateVersion { get => _selectedUpdateVersion; set => SetProperty(ref _selectedUpdateVersion, value); }
    public string SelectedUpdateSha256 { get => _selectedUpdateSha256; private set => SetProperty(ref _selectedUpdateSha256, value); }
    public string SelectedUpdateNotes { get => _selectedUpdateNotes; set => SetProperty(ref _selectedUpdateNotes, value); }
    public string UpdateStatusMessage { get => _updateStatusMessage; private set => SetProperty(ref _updateStatusMessage, value); }

    // Dashboard
    public string RemoteDeviceName { get => _remoteDeviceName; private set => SetProperty(ref _remoteDeviceName, value); }
    public string RemoteOsInfo { get => _remoteOsInfo; private set => SetProperty(ref _remoteOsInfo, value); }
    public string RemoteUser { get => _remoteUser; private set => SetProperty(ref _remoteUser, value); }
    public double CpuPercent { get => _cpuPercent; private set => SetProperty(ref _cpuPercent, value); }
    public double RamUsedMb { get => _ramUsedMb; private set { if (SetProperty(ref _ramUsedMb, value)) OnPropertyChanged(nameof(RamPercent)); } }
    public double RamTotalMb { get => _ramTotalMb; private set { if (SetProperty(ref _ramTotalMb, value)) OnPropertyChanged(nameof(RamPercent)); } }
    public double RamPercent => RamTotalMb > 0 ? Math.Clamp((RamUsedMb * 100d) / RamTotalMb, 0, 100) : 0;
    public double DiskFreeGb { get => _diskFreeGb; private set => SetProperty(ref _diskFreeGb, value); }
    public double DiskTotalGb { get => _diskTotalGb; private set => SetProperty(ref _diskTotalGb, value); }
    public string BatteryText { get => _batteryText; private set => SetProperty(ref _batteryText, value); }
    public string UptimeText { get => _uptimeText; private set => SetProperty(ref _uptimeText, value); }
    public string TelemetryCapturedAtText { get => _telemetryCapturedAtText; private set => SetProperty(ref _telemetryCapturedAtText, value); }
    public string DashboardStatusMessage { get => _dashboardStatusMessage; private set => SetProperty(ref _dashboardStatusMessage, value); }
    public string ClientUsageLiveText { get => _clientUsageLiveText; private set => SetProperty(ref _clientUsageLiveText, value); }
    public string RealtimeFeedText { get => _realtimeFeedText; private set => SetProperty(ref _realtimeFeedText, value); }
    public PointCollection CpuChartPoints { get => _cpuChartPoints; private set => SetProperty(ref _cpuChartPoints, value); }
    public PointCollection RamChartPoints { get => _ramChartPoints; private set => SetProperty(ref _ramChartPoints, value); }
    public string ChartSampleInfo { get => _chartSampleInfo; private set => SetProperty(ref _chartSampleInfo, value); }

    public bool AutoRefreshEnabled
    {
        get => _autoRefreshEnabled;
        set
        {
            if (SetProperty(ref _autoRefreshEnabled, value))
            {
                if (value) _autoRefreshTimer.Start();
                else _autoRefreshTimer.Stop();
            }
        }
    }

    // Security & Devices
    public string FirewallStatus { get => _firewallStatus; private set => SetProperty(ref _firewallStatus, value); }
    public string DefenderStatus { get => _defenderStatus; private set => SetProperty(ref _defenderStatus, value); }
    public string UpdateStatus { get => _updateStatus; private set => SetProperty(ref _updateStatus, value); }
    public string SecurityNotes { get => _securityNotes; private set => SetProperty(ref _securityNotes, value); }
    public string SecurityCheckedAtText { get => _securityCheckedAtText; private set => SetProperty(ref _securityCheckedAtText, value); }
    public string AdminActionMessage { get => _adminActionMessage; private set => SetProperty(ref _adminActionMessage, value); }
    public string RenameDeviceNameInput
    {
        get => _renameDeviceNameInput;
        set { if (SetProperty(ref _renameDeviceNameInput, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    // Screen Time & Schedule
    public bool ScreenTimeEnabled { get => _screenTimeEnabled; set => SetProperty(ref _screenTimeEnabled, value); }
    public string DailyLimitMinutesText { get => _dailyLimitMinutesText; set => SetProperty(ref _dailyLimitMinutesText, value); }
    public string WarningMinutesText { get => _warningMinutesText; set => SetProperty(ref _warningMinutesText, value); }
    public string PolicyStatusMessage { get => _policyStatusMessage; private set => SetProperty(ref _policyStatusMessage, value); }
    public DayOfWeek NewRuleDay { get => _newRuleDay; set => SetProperty(ref _newRuleDay, value); }
    public string NewRuleStartText { get => _newRuleStartText; set => SetProperty(ref _newRuleStartText, value); }
    public string NewRuleEndText { get => _newRuleEndText; set => SetProperty(ref _newRuleEndText, value); }
    public string NewRuleLabel { get => _newRuleLabel; set => SetProperty(ref _newRuleLabel, value); }
    public bool NewRuleIsStudy { get => _newRuleIsStudy; set => SetProperty(ref _newRuleIsStudy, value); }
    public DailyScheduleRuleDto? SelectedScheduleRule
    {
        get => _selectedScheduleRule;
        set { if (SetProperty(ref _selectedScheduleRule, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    // Applications
    public AppPolicyDto? SelectedAppPolicy
    {
        get => _selectedAppPolicy;
        set
        {
            if (SetProperty(ref _selectedAppPolicy, value))
            {
                if (value is not null) SelectedAppCategory = value.Category;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public AppCategory SelectedAppCategory { get => _selectedAppCategory; set => SetProperty(ref _selectedAppCategory, value); }

    // Notifications & Consented Support Viewer
    public string NotificationTitle { get => _notificationTitle; set => SetProperty(ref _notificationTitle, value); }
    public string NotificationMessage { get => _notificationMessage; set => SetProperty(ref _notificationMessage, value); }
    public string SupportPanelMessage { get => _supportPanelMessage; private set => SetProperty(ref _supportPanelMessage, value); }
    public ImageSource? SupportScreenImage { get => _supportScreenImage; private set => SetProperty(ref _supportScreenImage, value); }
    public string SupportViewerStatus { get => _supportViewerStatus; private set => SetProperty(ref _supportViewerStatus, value); }
    public bool RemoteControlInputEnabled { get => _remoteControlInputEnabled; set => SetProperty(ref _remoteControlInputEnabled, value); }
    public string SelectedStreamQualityPreset
    {
        get => _selectedStreamQualityPreset;
        set
        {
            if (SetProperty(ref _selectedStreamQualityPreset, value))
            {
                _ = ApplySelectedStreamQualityAsync();
            }
        }
    }
    public bool HasActiveSupportSession
    {
        get => _hasActiveSupportSession;
        private set
        {
            if (SetProperty(ref _hasActiveSupportSession, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public SupportRequestDto? SelectedSupportRequest
    {
        get => _selectedSupportRequest;
        set { if (SetProperty(ref _selectedSupportRequest, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    // Log filters
    public string LogEventFilter { get => _logEventFilter; set => SetProperty(ref _logEventFilter, value); }
    public string LogStatusFilter { get => _logStatusFilter; set => SetProperty(ref _logStatusFilter, value); }
    public int LogDaysFilter { get => _logDaysFilter; set => SetProperty(ref _logDaysFilter, value); }

    public int ReportDaysFilter { get => _reportDaysFilter; set => SetProperty(ref _reportDaysFilter, value); }
    public string UsageReportHeadline { get => _usageReportHeadline; private set => SetProperty(ref _usageReportHeadline, value); }
    public string NewExitPasswordInput { get => _newExitPasswordInput; set => SetProperty(ref _newExitPasswordInput, value); }
    public string ExitPasswordStatusMessage { get => _exitPasswordStatusMessage; private set => SetProperty(ref _exitPasswordStatusMessage, value); }

    public int WebDaysFilter { get => _webDaysFilter; set => SetProperty(ref _webDaysFilter, value); }
    public string WebSearchFilter { get => _webSearchFilter; set => SetProperty(ref _webSearchFilter, value); }
    public bool WebOnlyFlaggedFilter { get => _webOnlyFlaggedFilter; set => SetProperty(ref _webOnlyFlaggedFilter, value); }
    public string WebSafetyHeadline { get => _webSafetyHeadline; private set => SetProperty(ref _webSafetyHeadline, value); }
    public bool WebMonitoringEnabled { get => _webMonitoringEnabled; set => SetProperty(ref _webMonitoringEnabled, value); }
    public bool WebGamblingDetectionEnabled { get => _webGamblingDetectionEnabled; set => SetProperty(ref _webGamblingDetectionEnabled, value); }
    public bool WebDnsCacheCheckEnabled { get => _webDnsCacheCheckEnabled; set => SetProperty(ref _webDnsCacheCheckEnabled, value); }
    public bool WebBlockWithHostsEnabled { get => _webBlockWithHostsEnabled; set => SetProperty(ref _webBlockWithHostsEnabled, value); }
    public string WebBlockedDomainsText { get => _webBlockedDomainsText; set => SetProperty(ref _webBlockedDomainsText, value); }
    public string WebCustomKeywordsText { get => _webCustomKeywordsText; set => SetProperty(ref _webCustomKeywordsText, value); }
    public string WebPolicyStatusMessage { get => _webPolicyStatusMessage; private set => SetProperty(ref _webPolicyStatusMessage, value); }
    public bool AutoExportTxtEnabled { get => _autoExportTxtEnabled; set => SetProperty(ref _autoExportTxtEnabled, value); }
    public string TxtReportStatusMessage { get => _txtReportStatusMessage; private set => SetProperty(ref _txtReportStatusMessage, value); }
    public string DefaultTxtReportPath => _defaultTxtReportPath;

    public DeviceInfoDto? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                RenameDeviceNameInput = value?.DeviceName ?? string.Empty;
                OnPropertyChanged(nameof(ManagedTargetSummary));
                CommandManager.InvalidateRequerySuggested();
                if (value is { Role: DeviceRole.Client })
                {
                    _ = LoadScreenTimePolicyForDeviceAsync(value.Id);
                    _ = LoadRemoteClientConfigAsync(value.Id);
                }
            }
        }
    }

    public string ManagedTargetSummary => SelectedDevice is not null
        ? $"Đang quản lý: {SelectedDevice.DeviceName} ({SelectedDevice.Role} • {SelectedDevice.LastKnownVpnIp})"
        : "Chưa chọn thiết bị Client — tự động tìm khi kết nối hoặc bấm 'Tải danh sách thiết bị'.";

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public ICommand ToggleThemeCommand { get; }
    public ICommand RefreshNetworkCommand { get; }
    public ICommand TestConnectionCommand { get; }
    public ICommand PairDeviceCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand ClearPairingCommand { get; }
    public ICommand SaveRemoteClientConfigCommand { get; }
    public ICommand CheckUpdateStatusCommand { get; }
    public ICommand BrowseUpdateZipCommand { get; }
    public ICommand UploadUpdatePackageCommand { get; }
    public ICommand ApplyStagedUpdateCommand { get; }
    public ICommand CancelStagedUpdateCommand { get; }
    public ICommand RefreshDashboardCommand { get; }
    public ICommand RefreshDevicesCommand { get; }
    public ICommand RenameSelectedDeviceCommand { get; }
    public ICommand RotateSelectedTokenCommand { get; }
    public ICommand RevokeSelectedDeviceCommand { get; }
    public ICommand RestoreSelectedDeviceCommand { get; }
    public ICommand RefreshSecurityCommand { get; }
    public ICommand RequestDefenderScanCommand { get; }
    public ICommand RequestWindowsUpdateCommand { get; }
    public ICommand RequestLockScreenCommand { get; }
    public ICommand RequestRestartCommand { get; }
    public ICommand RequestShutdownCommand { get; }
    public ICommand SetExitPasswordCommand { get; }
    public ICommand RefreshUsageReportCommand { get; }
    public ICommand RefreshWebSafetyCommand { get; }
    public ICommand SaveWebSafetyPolicyCommand { get; }
    public ICommand ExportAndOpenTxtReportCommand { get; }
    public ICommand SaveTxtReportAsCommand { get; }
    public ICommand RefreshAuditLogsCommand { get; }
    public ICommand SaveScreenTimePolicyCommand { get; }
    public ICommand PauseScreenTimeCommand { get; }
    public ICommand ResumeScreenTimeCommand { get; }
    public ICommand ExtendScreenTimeCommand { get; }
    public ICommand AddScheduleRuleCommand { get; }
    public ICommand RemoveScheduleRuleCommand { get; }
    public ICommand ScanAppsCommand { get; }
    public ICommand ToggleAppRestrictCommand { get; }
    public ICommand ApplyAppCategoryCommand { get; }
    public ICommand SendNotificationCommand { get; }
    public ICommand RefreshSupportRequestsCommand { get; }
    public ICommand InviteRemoteControlCommand { get; }
    public ICommand RequestSupportSessionCommand { get; }
    public ICommand EndSupportSessionCommand { get; }
    public ICommand OpenRemoteControlWindowCommand { get; }

    private void WireRealtimeEvents()
    {
        _networkService.ConnectionStateChanged += (_, state) =>
            RunOnUiThread(() => ConnectionStateText = state.ToString());

        if (_networkService is not RadminVpnNetworkService radminService)
        {
            return;
        }

        radminService.HeartbeatSucceeded += (_, serverTime) =>
            RunOnUiThread(() => LastHeartbeatDisplay = serverTime.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss"));
        radminService.SetTokenRefreshHandler(RefreshAccessTokenAsync);

        radminService.RegisterHubHandler<ScreenTimeUsageStatusDto>("ScreenTimeUsageUpdated", usage =>
        {
            RunOnUiThread(() =>
            {
                ClientUsageLiveText = usage.IsPolicyEnabled
                    ? $"Client đã dùng {usage.UsedMinutesToday}/{usage.DailyLimitMinutes} phút (còn {usage.RemainingMinutes} phút){(usage.IsPaused ? " [TẠM DỪNG]" : "")} — cập nhật {usage.UpdatedAtUtc.ToLocalTime():HH:mm:ss}"
                    : $"Client đã dùng {usage.UsedMinutesToday} phút (chính sách đang tắt) — {usage.UpdatedAtUtc.ToLocalTime():HH:mm:ss}";
            });
        });

        radminService.RegisterHubHandler<PolicyExecutionResultDto>("PolicyExecutionReported", report =>
        {
            RunOnUiThread(() =>
                RealtimeFeedText = $"[{report.ExecutedAtUtc?.ToLocalTime():HH:mm:ss}] Client báo cáo áp dụng {report.PolicyType}: {(report.AppliedSuccessfully ? "THÀNH CÔNG" : "LỖI")} — {report.Summary}");
        });

        radminService.RegisterHubHandler<RemoteActionDecisionDto>("RemoteActionCompleted", decision =>
        {
            RunOnUiThread(() =>
                RealtimeFeedText = $"[{decision.DecidedAtUtc.ToLocalTime():HH:mm:ss}] Phản hồi lệnh {decision.ActionType}: {decision.Message}");
        });

        radminService.RegisterHubHandler<DownloadActivityRecordDto>("DownloadDetected", dl =>
        {
            RunOnUiThread(() =>
            {
                DownloadHistory.Insert(0, dl);
                RealtimeFeedText = $"[{dl.DetectedAtUtc.ToLocalTime():HH:mm:ss}] Client vừa tải xuống: {dl.FileName} ({dl.FileSizeBytes / 1024d:F1} KB)";
            });
        });

        radminService.RegisterHubHandler<WebSafetyAlertEventDto>("WebSafetyAlert", alert =>
        {
            RunOnUiThread(() =>
            {
                RealtimeFeedText = $"⚠ [{alert.DetectedAtUtc.ToLocalTime():HH:mm:ss}] CẢNH BÁO WEB ĐỎ ĐEN / HẠN CHẾ: {alert.Domain} ({alert.BrowserName} • {alert.Source}) — {alert.FlagReason}";
                WebGamblingAlerts.Insert(0, new WebVisitRecordDto(
                    Guid.NewGuid(),
                    alert.DeviceId,
                    alert.BrowserName,
                    alert.Domain,
                    $"https://{alert.Domain}/",
                    alert.FlagReason,
                    1,
                    alert.DetectedAtUtc,
                    IsFlaggedGambling: true,
                    alert.FlagReason,
                    alert.Source));
                WebSafetyHeadline = $"⚠ Vừa phát hiện truy cập nghi ngờ đỏ đen/hạn chế: {alert.Domain} ({alert.BrowserName}) lúc {alert.DetectedAtUtc.ToLocalTime():HH:mm:ss}!";
            });
        });

        radminService.RegisterHubHandler<SupportRequestDto>("SupportSessionUpdated", updated =>
        {
            RunOnUiThread(() =>
            {
                if (updated.SessionState != SupportSessionState.Active)
                {
                    if (_activeSupportRequestId == updated.Id)
                    {
                        _activeSupportRequestId = null;
                        _activeSupportDeviceId = null;
                        HasActiveSupportSession = false;
                    }
                    SupportScreenImage = null;
                    SupportViewerStatus = $"Phiên '{updated.Subject}': trạng thái {updated.SessionState} (màn hình & điều khiển đã ngắt).";
                }
                else
                {
                    _activeSupportRequestId = updated.Id;
                    _activeSupportDeviceId = updated.DeviceId;
                    HasActiveSupportSession = true;
                    SupportViewerStatus = $"Phiên '{updated.Subject}' ĐÃ ĐƯỢC CLIENT CHẤP THUẬN — đang nhận màn hình & sẵn sàng điều khiển!";
                }
            });
        });

        radminService.RegisterHubHandler<SupportScreenFrameDto>("SupportFrameReceived", frame =>
        {
            try
            {
                // Giải mã JPEG & Freeze hoàn toàn trên luồng nền (không khóa luồng UI WPF!)
                var bytes = Convert.FromBase64String(frame.JpegBase64);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();

                // Tính FPS thực tế trong cửa sổ trượt 2 giây gần nhất
                double measuredFps;
                var nowTick = Environment.TickCount64;
                lock (_fpsLock)
                {
                    _recentFrameTicks.Enqueue(nowTick);
                    while (_recentFrameTicks.Count > 0 && (nowTick - _recentFrameTicks.Peek()) > 2000)
                    {
                        _recentFrameTicks.Dequeue();
                    }
                    measuredFps = _recentFrameTicks.Count / 2.0;
                }

                // Luôn giữ khung MỚI NHẤT và bỏ qua khung cũ nếu UI đang bận -> 0 trễ tích lũy!
                Interlocked.Exchange(ref _pendingSupportFrame, bmp);
                if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
                {
                    var dispatcher = Application.Current?.Dispatcher;
                    dispatcher?.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        Interlocked.Exchange(ref _renderScheduled, 0);
                        var latest = Interlocked.Exchange(ref _pendingSupportFrame, null);
                        if (latest is null) return;

                        _activeSupportRequestId = frame.SupportRequestId;
                        _activeSupportDeviceId = frame.DeviceId;
                        if (!HasActiveSupportSession) HasActiveSupportSession = true;

                        SupportScreenImage = latest;
                        SupportViewerStatus = $"Đang điều khiển ({frame.Width}x{frame.Height}) • {measuredFps:F1} FPS • {(RemoteControlInputEnabled ? "Chuột/Phím BẬT" : "Chỉ xem")} • {frame.CapturedAtUtc.ToLocalTime():HH:mm:ss}";
                    });
                }
            }
            catch
            {
                // Bỏ qua khung hình lỗi giải mã.
            }
        });
    }

    private async Task InitializeOnStartupAsync()
    {
        await LoadSavedProfileAsync();
        if (!string.IsNullOrWhiteSpace(_profile.TargetHost))
        {
            await ResolveTargetClientDeviceIdAsync();
            // Tự kết nối SignalR ngay khi mở Admin nếu đã từng ghép nối, để nhận khung hình hỗ trợ & sự kiện tức thì.
            await EnsureRealtimeConnectedAsync();
            if (AutoExportTxtEnabled)
            {
                _ = ExportConsolidatedTxtAsync(openAfterSave: false, silent: true);
            }
        }
    }

    public void RefreshNetworkInfo()
    {
        VpnInterfaceInfoDto? vpn = _vpnDetector.DetectPreferredVpnInterface(_networkOptions.PreferredVpnInterfaceName);
        if (vpn is not null)
        {
            LocalVpnIp = vpn.IpAddress;
            RadminStatusText = $"Đã phát hiện {vpn.InterfaceName} (Đang hoạt động)";
            _logger.LogInformation("Admin phát hiện giao diện Radmin VPN: {Interface} ({Ip})", vpn.InterfaceName, vpn.IpAddress);
        }
        else
        {
            LocalVpnIp = "Chưa phát hiện";
            RadminStatusText = "Chưa thấy Radmin VPN đang kết nối";
            _logger.LogWarning("Admin chưa phát hiện giao diện Radmin VPN đang hoạt động.");
        }

        LastCheckedUtc = DateTimeOffset.UtcNow;
    }

    private async Task LoadSavedProfileAsync()
    {
        _profile = await _configStore.LoadAsync();
        RunOnUiThread(() =>
        {
            if (!string.IsNullOrWhiteSpace(_profile.TargetHost)) ClientVpnIp = _profile.TargetHost;
            if (_profile.Port > 0 && _profile.Port <= 65535) ServicePortText = _profile.Port.ToString();
            PairedDeviceSummary = _profile.PairedDeviceId.HasValue
                ? $"Đã lưu thiết bị: {_profile.PairedDeviceName ?? "Client"} ({_profile.TargetHost}:{_profile.Port})"
                : "Chưa ghép nối thiết bị nào.";
        });
    }

    private async Task RefreshDashboardAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync())
            {
                DashboardStatusMessage = "Chưa kết nối hoặc chưa ghép nối Client.";
                return;
            }

            var resp = await _networkService.GetAsync<DeviceDashboardSnapshotDto>("/api/telemetry/current");
            if (!resp.Success || resp.Data is null)
            {
                DashboardStatusMessage = $"Không lấy được telemetry [{resp.ErrorCode}]: {resp.Message}";
                return;
            }

            var historyResp = await _networkService.GetAsync<IReadOnlyList<TelemetrySnapshotDto>>("/api/telemetry/history?limit=24");

            var d = resp.Data;
            RunOnUiThread(() =>
            {
                RemoteDeviceName = d.DeviceName;
                RemoteUser = d.WindowsUserName;
                RemoteOsInfo = d.OperatingSystem;
                CpuPercent = d.CpuUsagePercent;
                RamUsedMb = d.RamUsedMb;
                RamTotalMb = d.RamTotalMb;
                DiskFreeGb = d.DiskFreeGb;
                DiskTotalGb = d.DiskTotalGb;
                BatteryText = d.BatteryPercent.HasValue
                    ? $"{d.BatteryPercent:F0}% {(d.IsCharging == true ? "(Đang sạc)" : "(Dùng pin)")}"
                    : "Không có pin / Máy bàn";
                var ts = TimeSpan.FromSeconds(d.UptimeSeconds);
                UptimeText = $"{(int)ts.TotalHours} giờ {ts.Minutes} phút";
                TelemetryCapturedAtText = $"Đo lúc: {d.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}";
                DashboardStatusMessage = d.IsDiskLowWarning
                    ? "Cảnh báo: Dung lượng ổ hệ thống của Client sắp đầy!"
                    : "Dữ liệu phần cứng đã cập nhật trực tiếp.";

                if (historyResp.Success && historyResp.Data is { Count: > 0 } history)
                {
                    UpdateTelemetryCharts(history);
                }
            });
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateTelemetryCharts(IReadOnlyList<TelemetrySnapshotDto> newestFirst)
    {
        var ordered = newestFirst.OrderBy(h => h.CapturedAtUtc).ToList();
        const double chartWidth = 540.0;
        const double chartHeight = 90.0;

        var cpuPts = new PointCollection();
        var ramPts = new PointCollection();

        for (var i = 0; i < ordered.Count; i++)
        {
            var x = ordered.Count == 1 ? chartWidth : (i * chartWidth) / (ordered.Count - 1);
            var cpuY = chartHeight - (Math.Clamp(ordered[i].CpuUsagePercent, 0, 100) / 100.0 * chartHeight);
            var ramPct = ordered[i].RamTotalMb > 0 ? (ordered[i].RamUsedMb * 100.0) / ordered[i].RamTotalMb : 0;
            var ramY = chartHeight - (Math.Clamp(ramPct, 0, 100) / 100.0 * chartHeight);

            cpuPts.Add(new Point(x, cpuY));
            ramPts.Add(new Point(x, ramY));
        }

        CpuChartPoints = cpuPts;
        RamChartPoints = ramPts;
        ChartSampleInfo = $"{ordered.Count} mẫu gần nhất ({ordered.First().CapturedAtUtc.ToLocalTime():HH:mm:ss} → {ordered.Last().CapturedAtUtc.ToLocalTime():HH:mm:ss})";
    }

    private async Task RefreshDevicesAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { AdminActionMessage = "Chưa kết nối hoặc chưa ghép nối Client."; return; }
            var resp = await _networkService.GetAsync<IReadOnlyList<DeviceInfoDto>>("/api/devices");
            if (!resp.Success || resp.Data is null) { AdminActionMessage = $"Không tải được danh sách thiết bị [{resp.ErrorCode}]: {resp.Message}"; return; }

            RunOnUiThread(() =>
            {
                var previousId = SelectedDevice?.Id;
                PairedDevices.Clear();
                foreach (var d in resp.Data) PairedDevices.Add(d);

                var preferredClient = PairedDevices.FirstOrDefault(d => d.Id == previousId && d.Role == DeviceRole.Client)
                    ?? PairedDevices.FirstOrDefault(d => d.Role == DeviceRole.Client && d.IsPaired)
                    ?? PairedDevices.FirstOrDefault(d => d.Role == DeviceRole.Client);

                if (preferredClient is not null) SelectedDevice = preferredClient;

                AdminActionMessage = preferredClient is not null
                    ? $"Đã tải {PairedDevices.Count} thiết bị — đang chọn Client '{preferredClient.DeviceName}'."
                    : $"Đã tải {PairedDevices.Count} thiết bị (chưa thấy thiết bị vai trò Client — hãy bấm 'Đăng ký máy Client này' trên máy Win 10).";
            });
        }
        finally { IsBusy = false; }
    }

    private async Task RenameSelectedDeviceAsync()
    {
        if (SelectedDevice is null) return;
        var newName = (RenameDeviceNameInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName.Length > 80)
        {
            AdminActionMessage = "Tên thiết bị phải dài từ 1 đến 80 ký tự.";
            return;
        }

        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { AdminActionMessage = "Chưa kết nối Client."; return; }
            var targetId = SelectedDevice.Id;
            var resp = await _networkService.PostAsync<RenameDeviceRequestDto, DeviceInfoDto>(
                $"/api/devices/{targetId}/rename",
                new RenameDeviceRequestDto(newName));

            if (!resp.Success || resp.Data is null)
            {
                AdminActionMessage = $"Đổi tên thất bại [{resp.ErrorCode}]: {resp.Message}";
                return;
            }

            var updated = resp.Data;
            if (updated.Role == DeviceRole.Client)
            {
                _profile.PairedDeviceName = $"{updated.DeviceName} ({updated.Role})";
                await _configStore.SaveAsync(_profile);
            }

            RunOnUiThread(() =>
            {
                for (var i = 0; i < PairedDevices.Count; i++)
                {
                    if (PairedDevices[i].Id == updated.Id)
                    {
                        PairedDevices[i] = updated;
                        break;
                    }
                }
                SelectedDevice = updated;
                if (updated.Role == DeviceRole.Client)
                {
                    RemoteDeviceName = updated.DeviceName;
                    PairedDeviceSummary = $"Đã lưu thiết bị: {updated.DeviceName} ({updated.Role}) ({_profile.TargetHost}:{_profile.Port})";
                }
                OnPropertyChanged(nameof(ManagedTargetSummary));
                AdminActionMessage = $"Đã đổi tên thiết bị thành '{updated.DeviceName}' thành công!";
            });
        }
        finally { IsBusy = false; }
    }

    private async Task RotateSelectedTokenAsync()
    {
        if (SelectedDevice is null) return;
        IsBusy = true;
        try
        {
            var resp = await _networkService.PostAsync<object, RotateTokenResponseDto>($"/api/devices/{SelectedDevice.Id}/rotate-token", new { });
            AdminActionMessage = resp.Success && resp.Data is not null
                ? $"Đã xoay vòng token cho '{SelectedDevice.DeviceName}' (phiên bản v{resp.Data.TokenVersion})."
                : $"Thất bại: {resp.Message}";
            await RefreshDevicesAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task RevokeSelectedDeviceAsync()
    {
        if (SelectedDevice is null) return;
        var confirm = MessageBox.Show(
            $"Thu hồi quyền và hủy ghép nối thiết bị '{SelectedDevice.DeviceName}'?",
            "Xác nhận thu hồi quyền", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var resp = await _networkService.PostAsync<RevokeDeviceRequestDto, DeviceInfoDto>(
                $"/api/devices/{SelectedDevice.Id}/revoke", new RevokeDeviceRequestDto("Thu hồi từ giao diện Admin"));
            AdminActionMessage = resp.Success ? $"Đã thu hồi quyền thiết bị '{SelectedDevice.DeviceName}'." : $"Thất bại: {resp.Message}";
            await RefreshDevicesAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task RestoreSelectedDeviceAsync()
    {
        if (SelectedDevice is null) return;
        IsBusy = true;
        try
        {
            var resp = await _networkService.PostAsync<object, RestoreDeviceResponseDto>($"/api/admin/devices/{SelectedDevice.Id}/restore", new { });
            AdminActionMessage = resp.Success && resp.Data is not null
                ? $"Đã khôi phục quyền quản lý cho '{resp.Data.DeviceName}' (phiên bản token mới: v{resp.Data.TokenVersion})."
                : $"Khôi phục thất bại: {resp.Message}";
            await RefreshDevicesAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshSecurityAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { AdminActionMessage = "Chưa kết nối hoặc chưa ghép nối Client."; return; }
            var resp = await _networkService.GetAsync<SecurityStatusDto>("/api/security/status");
            if (!resp.Success || resp.Data is null) { AdminActionMessage = $"Không lấy được trạng thái bảo mật: {resp.Message}"; return; }

            var s = resp.Data;
            RunOnUiThread(() =>
            {
                FirewallStatus = s.WindowsFirewallStatus;
                DefenderStatus = s.MicrosoftDefenderStatus;
                UpdateStatus = s.WindowsUpdateStatus;
                SecurityNotes = s.Notes ?? string.Empty;
                SecurityCheckedAtText = $"Kiểm tra lúc: {s.CheckedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}";
            });
        }
        finally { IsBusy = false; }
    }

    private async Task RequestRemoteActionAsync(RemoteActionType action)
    {
        IsBusy = true;
        try
        {
            var targetId = await ResolveTargetClientDeviceIdAsync() ?? Guid.Empty;
            if (!await EnsureAuthenticatedEndpointAsync()) { AdminActionMessage = "Chưa kết nối hoặc chưa ghép nối Client."; return; }

            var resp = await _networkService.PostAsync<RemoteActionRequestDto, RemoteActionResponseDto>(
                "/api/security/actions", new RemoteActionRequestDto(targetId, action, "Lệnh quản trị trực tiếp từ Admin"));
            AdminActionMessage = resp.Success && resp.Data is not null ? resp.Data.Message : $"Yêu cầu thất bại: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task SetAdminExitPasswordAsync()
    {
        if (string.IsNullOrWhiteSpace(NewExitPasswordInput) || NewExitPasswordInput.Trim().Length < 6)
        {
            ExitPasswordStatusMessage = "Mật khẩu chống tắt app phải dài tối thiểu 6 ký tự.";
            return;
        }

        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { ExitPasswordStatusMessage = "Chưa kết nối tới Client."; return; }
            var resp = await _networkService.PostAsync<SetAdminExitPasswordRequestDto, AdminExitPasswordPolicyDto>(
                "/api/admin/exit-password",
                new SetAdminExitPasswordRequestDto(NewExitPasswordInput.Trim()));

            if (resp.Success)
            {
                NewExitPasswordInput = string.Empty;
                ExitPasswordStatusMessage = "Đã đặt mật khẩu bảo vệ! Người dùng Client không thể thoát app, tắt tự khởi động hay ngắt ghép nối nếu thiếu mật khẩu này.";
            }
            else
            {
                ExitPasswordStatusMessage = $"Thiết lập thất bại: {resp.Message}";
            }
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshUsageReportAsync()
    {
        IsBusy = true;
        try
        {
            var clientId = await ResolveTargetClientDeviceIdAsync();
            if (!await EnsureAuthenticatedEndpointAsync()) { UsageReportHeadline = "Chưa kết nối tới Client."; return; }

            var query = clientId.HasValue
                ? $"/api/activity/report?deviceId={clientId.Value}&days={Math.Clamp(ReportDaysFilter, 1, 90)}"
                : $"/api/activity/report?days={Math.Clamp(ReportDaysFilter, 1, 90)}";

            var resp = await _networkService.GetAsync<ActivityReportSummaryDto>(query);
            if (!resp.Success || resp.Data is null) { UsageReportHeadline = $"Lỗi tải báo cáo: {resp.Message}"; return; }

            var r = resp.Data;
            RunOnUiThread(() =>
            {
                UsageReportHeadline = $"Hôm nay: {r.TotalHoursToday:F2} giờ ({r.TotalMinutesToday:F0} phút) • {ReportDaysFilter} ngày gần đây: {r.TotalHoursInRange:F2} giờ ({r.Sessions.Count} phiên, {r.AppUsages.Count} mục app, {r.Downloads.Count} tệp tải xuống)";
                DeviceSessions.Clear();
                foreach (var s in r.Sessions) DeviceSessions.Add(s);
                AppUsageHistory.Clear();
                foreach (var a in r.AppUsages) AppUsageHistory.Add(a);
                DownloadHistory.Clear();
                foreach (var d in r.Downloads) DownloadHistory.Add(d);
            });
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshWebSafetyAsync()
    {
        IsBusy = true;
        try
        {
            var targetId = await ResolveTargetClientDeviceIdAsync();
            if (!targetId.HasValue)
            {
                WebSafetyHeadline = "Chưa tìm thấy máy Client đang ghép nối.";
                return;
            }

            var days = Math.Clamp(WebDaysFilter, 1, 90);
            var encodedSearch = Uri.EscapeDataString((WebSearchFilter ?? string.Empty).Trim());
            var summaryResp = await _networkService.GetAsync<WebSafetySummaryDto>(
                $"/api/web-safety/summary/{targetId.Value}?days={days}&onlyFlagged={WebOnlyFlaggedFilter}&search={encodedSearch}");

            var policyResp = await _networkService.GetAsync<WebSafetyPolicyDto>(
                $"/api/web-safety/policy/{targetId.Value}");

            RunOnUiThread(() =>
            {
                if (summaryResp.Success && summaryResp.Data is not null)
                {
                    var s = summaryResp.Data;
                    WebGamblingAlerts.Clear();
                    foreach (var a in s.GamblingAlerts) WebGamblingAlerts.Add(a);

                    WebRecentVisits.Clear();
                    foreach (var v in s.RecentVisits) WebRecentVisits.Add(v);

                    WebSafetyHeadline = s.GamblingAlertCount > 0
                        ? $"⚠ PHÁT HIỆN {s.GamblingAlertCount} LƯỢT CẢNH BÁO WEB ĐỎ ĐEN / HẠN CHẾ trong {s.DaysWindow} ngày qua! (Tổng: {s.TotalVisits} lượt • {s.UniqueDomainsCount} tên miền)"
                        : $"An toàn trong {s.DaysWindow} ngày qua: 0 cảnh báo web đỏ đen • Tổng {s.TotalVisits} lượt truy cập ({s.UniqueDomainsCount} tên miền).";
                }
                else
                {
                    WebSafetyHeadline = $"Không tải được dữ liệu An toàn Web: {summaryResp.Message}";
                }

                if (policyResp.Success && policyResp.Data is not null)
                {
                    var p = policyResp.Data;
                    WebMonitoringEnabled = p.MonitoringEnabled;
                    WebGamblingDetectionEnabled = p.GamblingDetectionEnabled;
                    WebDnsCacheCheckEnabled = p.DnsCacheCheckEnabled;
                    WebBlockWithHostsEnabled = p.BlockWithHostsEnabled;
                    WebBlockedDomainsText = string.Join(", ", p.CustomBlockedDomains);
                    WebCustomKeywordsText = string.Join(", ", p.CustomKeywords);
                }
            });
        }
        finally { IsBusy = false; }
    }

    private async Task SaveWebSafetyPolicyAsync()
    {
        IsBusy = true;
        try
        {
            var targetId = await ResolveTargetClientDeviceIdAsync();
            if (!targetId.HasValue)
            {
                WebPolicyStatusMessage = "Chưa tìm thấy thiết bị Client đang ghép nối.";
                return;
            }

            var domains = (WebBlockedDomainsText ?? string.Empty)
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();

            var keywords = (WebCustomKeywordsText ?? string.Empty)
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length >= 2)
                .ToList();

            var req = new UpdateWebSafetyPolicyRequestDto(
                WebMonitoringEnabled,
                WebGamblingDetectionEnabled,
                WebDnsCacheCheckEnabled,
                WebBlockWithHostsEnabled,
                domains,
                keywords);

            var resp = await _networkService.PostAsync<UpdateWebSafetyPolicyRequestDto, WebSafetyPolicyDto>(
                $"/api/web-safety/policy/{targetId.Value}", req);

            WebPolicyStatusMessage = resp.Success
                ? $"Đã lưu & đẩy chính sách An toàn Web xuống Client ({domains.Count} tên miền hạn chế, {keywords.Count} từ khóa)."
                : $"Lưu chính sách thất bại: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task<string?> FetchConsolidatedTxtContentAsync(int days)
    {
        var targetId = await ResolveTargetClientDeviceIdAsync();
        if (!targetId.HasValue) return null;

        var clampedDays = Math.Clamp(days, 1, 90);
        // Ưu tiên gọi API tổng hợp mới trên Server v1.7.0+
        var serverTxt = await _networkService.GetAsync<string>($"/api/reports/export-txt?deviceId={targetId.Value}&days={clampedDays}");
        if (serverTxt.Success && !string.IsNullOrWhiteSpace(serverTxt.Data))
        {
            return serverTxt.Data;
        }

        // Tương thích ngược với Server cũ hơn (v1.6.x): tự gom từ các endpoint hiện có và định dạng y hệt!
        var fromUtcIso = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-clampedDays).ToString("O"));
        var actResp = await _networkService.GetAsync<ActivityReportSummaryDto>($"/api/activity/report?deviceId={targetId.Value}&days={clampedDays}");
        var webResp = await _networkService.GetAsync<WebSafetySummaryDto>($"/api/web-safety/summary/{targetId.Value}?days={clampedDays}");
        var logResp = await _networkService.GetAsync<IReadOnlyList<AuditLogDto>>($"/api/audit-logs?limit=60&fromUtc={fromUtcIso}");

        if (!actResp.Success && !webResp.Success && !logResp.Success)
        {
            return null;
        }

        var displayName = SelectedDevice?.DeviceName ?? RemoteDeviceName;
        return ConsolidatedReportFormatter.BuildTextReport(
            displayName,
            clampedDays,
            actResp.Success ? actResp.Data : null,
            webResp.Success ? webResp.Data : null,
            logResp.Success ? logResp.Data : null);
    }

    private async Task ExportConsolidatedTxtAsync(bool openAfterSave, bool silent = false)
    {
        if (!silent) IsBusy = true;
        try
        {
            var days = Math.Max(ReportDaysFilter, WebDaysFilter);
            var content = await FetchConsolidatedTxtContentAsync(days);
            if (string.IsNullOrWhiteSpace(content))
            {
                if (!silent)
                {
                    TxtReportStatusMessage = "Chưa lấy được dữ liệu từ máy Client để ghi file .txt (kiểm tra kết nối Radmin VPN).";
                }
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_defaultTxtReportPath)!);
            // UTF-8 kèm BOM để mở bằng Notepad trên Windows hiển thị tiếng Việt có dấu hoàn hảo
            await File.WriteAllTextAsync(_defaultTxtReportPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            RunOnUiThread(() =>
                TxtReportStatusMessage = $"Đã cập nhật file .txt lúc {DateTime.Now:HH:mm:ss} → {_defaultTxtReportPath}");

            if (openAfterSave)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _defaultTxtReportPath,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                TxtReportStatusMessage = $"Lỗi ghi/mở file .txt: {ex.Message}";
            }
        }
        finally
        {
            if (!silent) IsBusy = false;
        }
    }

    private async Task SaveTxtReportAsAsync()
    {
        IsBusy = true;
        try
        {
            var days = Math.Max(ReportDaysFilter, WebDaysFilter);
            var content = await FetchConsolidatedTxtContentAsync(days);
            if (string.IsNullOrWhiteSpace(content))
            {
                TxtReportStatusMessage = "Chưa lấy được dữ liệu từ Client để lưu bản sao .txt.";
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "Lưu báo cáo sử dụng tổng hợp (.txt)",
                Filter = "Tệp văn bản (*.txt)|*.txt",
                FileName = $"NhatKy_Client_{DateTime.Now:yyyyMMdd_HHmm}.txt",
                InitialDirectory = Path.GetDirectoryName(_defaultTxtReportPath)
            };

            if (dlg.ShowDialog() == true)
            {
                await File.WriteAllTextAsync(dlg.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                TxtReportStatusMessage = $"Đã lưu bản sao .txt thành công: {dlg.FileName}";
                Process.Start(new ProcessStartInfo { FileName = dlg.FileName, UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            TxtReportStatusMessage = $"Lỗi lưu bản sao .txt: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshAuditLogsAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { AdminActionMessage = "Chưa kết nối hoặc chưa ghép nối Client."; return; }

            var fromUtc = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-Math.Clamp(LogDaysFilter, 1, 90)).ToString("O"));
            var query = $"/api/audit-logs?limit=200&fromUtc={fromUtc}";
            if (LogEventFilter != "Tất cả" && Enum.TryParse<AuditEventType>(LogEventFilter, out var ev))
            {
                query += $"&eventType={ev}";
            }
            if (LogStatusFilter != "Tất cả" && Enum.TryParse<AuditStatus>(LogStatusFilter, out var st))
            {
                query += $"&status={st}";
            }

            var resp = await _networkService.GetAsync<IReadOnlyList<AuditLogDto>>(query);
            if (!resp.Success || resp.Data is null) { AdminActionMessage = $"Không tải được nhật ký: {resp.Message}"; return; }

            RunOnUiThread(() =>
            {
                AuditLogs.Clear();
                foreach (var entry in resp.Data) AuditLogs.Add(entry);
            });
        }
        finally { IsBusy = false; }
    }

    private async Task<Guid?> ResolveTargetClientDeviceIdAsync()
    {
        if (SelectedDevice is { Role: DeviceRole.Client }) return SelectedDevice.Id;
        if (!await EnsureAuthenticatedEndpointAsync()) return null;

        var resp = await _networkService.GetAsync<IReadOnlyList<DeviceInfoDto>>("/api/devices");
        if (!resp.Success || resp.Data is null) return null;

        var client = resp.Data.FirstOrDefault(d => d.Role == DeviceRole.Client && d.IsPaired)
            ?? resp.Data.FirstOrDefault(d => d.Role == DeviceRole.Client);

        RunOnUiThread(() =>
        {
            PairedDevices.Clear();
            foreach (var d in resp.Data) PairedDevices.Add(d);
            if (client is not null) SelectedDevice = client;
        });

        return client?.Id;
    }

    private async Task LoadScreenTimePolicyForDeviceAsync(Guid clientId)
    {
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) return;
            var resp = await _networkService.GetAsync<ScreenTimePolicyDto?>($"/api/policies/screen-time/{clientId}");
            if (!resp.Success || resp.Data is null) return;

            var p = resp.Data;
            RunOnUiThread(() =>
            {
                ScreenTimeEnabled = p.IsEnabled;
                DailyLimitMinutesText = p.DailyLimitMinutes.ToString();
                WarningMinutesText = p.WarningBeforeMinutes.ToString();
                ScheduleRules.Clear();
                if (p.Rules is not null)
                {
                    foreach (var r in p.Rules) ScheduleRules.Add(r);
                }
                PolicyStatusMessage = p.IsPaused
                    ? $"Chính sách hiện tại đang TẠM DỪNG ({p.DailyLimitMinutes} phút/ngày)."
                    : $"Đã tải chính sách hiện hành: {p.DailyLimitMinutes} phút/ngày, {ScheduleRules.Count} khung giờ theo tuần.";
            });
        }
        catch { }
    }

    private async Task LoadRemoteClientConfigAsync(Guid clientId)
    {
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) return;
            var resp = await _networkService.GetAsync<ClientRemoteConfigDto>($"/api/admin/devices/{clientId}/config");
            if (!resp.Success || resp.Data is null) return;

            var c = resp.Data;
            RunOnUiThread(() =>
            {
                RemoteHeartbeatSecondsText = c.HeartbeatIntervalSeconds.ToString();
                RemoteTelemetrySecondsText = c.TelemetryIntervalSeconds.ToString();
                RemoteOfflinePolicyEnabled = c.AllowOfflinePolicyEnforcement;
                RemoteAutoNotifyEnabled = c.AutoNotifyPolicyChanges;
            });
        }
        catch { }
    }

    private async Task SaveRemoteClientConfigAsync()
    {
        if (!int.TryParse(RemoteHeartbeatSecondsText.Trim(), out var hb) || !int.TryParse(RemoteTelemetrySecondsText.Trim(), out var tel))
        {
            RemoteConfigStatusMessage = "Chu kỳ heartbeat và telemetry phải là số nguyên hợp lệ.";
            return;
        }

        IsBusy = true;
        try
        {
            var clientId = await ResolveTargetClientDeviceIdAsync();
            if (!clientId.HasValue) { RemoteConfigStatusMessage = "Chưa tìm thấy thiết bị Client."; return; }

            var resp = await _networkService.PostAsync<UpdateClientRemoteConfigRequestDto, ClientRemoteConfigDto>(
                $"/api/admin/devices/{clientId.Value}/config",
                new UpdateClientRemoteConfigRequestDto(hb, tel, RemoteOfflinePolicyEnabled, RemoteAutoNotifyEnabled));
            RemoteConfigStatusMessage = resp.Success
                ? $"Đã đẩy cấu hình từ xa tới '{SelectedDevice?.DeviceName}' (heartbeat={resp.Data?.HeartbeatIntervalSeconds}s)."
                : $"Cập nhật thất bại: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshUpdateStatusAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { UpdateStatusMessage = "Chưa kết nối tới Client."; return; }
            var resp = await _networkService.GetAsync<UpdateStatusResponseDto>("/api/admin/updates/status");
            if (!resp.Success || resp.Data is null) { UpdateStatusMessage = $"Lỗi kiểm tra phiên bản: {resp.Message}"; return; }

            var d = resp.Data;
            RunOnUiThread(() =>
            {
                ClientServerVersionText = $"Phiên bản trên Client: v{d.CurrentVersion}";
                StagedUpdateSummary = d.StagedUpdate is { } st
                    ? $"Gói đang chờ: v{st.Version} ({st.FileSizeBytes / (1024d * 1024d):F1} MB • SHA256={st.Sha256[..12]}... • tải lúc {st.StagedAtUtc.ToLocalTime():HH:mm:ss})"
                    : "Chưa có gói cập nhật nào đang chờ trên Client.";
                UpdateStatusMessage = "Đã cập nhật trạng thái phiên bản từ Client.";
            });
        }
        finally { IsBusy = false; }
    }

    private async Task BrowseUpdateZipAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn gói cập nhật Family Laptop Manager Client (.zip)",
            Filter = "Gói cập nhật ZIP (*.zip)|*.zip"
        };

        if (dialog.ShowDialog() != true) return;

        SelectedUpdateZipPath = dialog.FileName;
        UpdateStatusMessage = "Đang tính mã băm SHA-256 cho gói cập nhật...";
        IsBusy = true;
        try
        {
            var sha = await Task.Run(() =>
            {
                using var fs = File.OpenRead(dialog.FileName);
                return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            });
            SelectedUpdateSha256 = sha;

            // Gợi ý phiên bản từ tên tệp (ví dụ FamilyLaptopManager-Client-v1.2.0.zip)
            var fileName = Path.GetFileNameWithoutExtension(dialog.FileName);
            var idx = fileName.LastIndexOf("-v", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && idx + 2 < fileName.Length)
            {
                SelectedUpdateVersion = fileName[(idx + 2)..];
            }

            UpdateStatusMessage = $"Đã sẵn sàng tải lên (SHA-256: {sha[..16]}...).";
        }
        finally { IsBusy = false; }
    }

    private async Task UploadUpdatePackageAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedUpdateZipPath) || !File.Exists(SelectedUpdateZipPath))
        {
            UpdateStatusMessage = "Vui lòng chọn tệp gói cập nhật (.zip) hợp lệ trước.";
            return;
        }

        if (_networkService is not RadminVpnNetworkService radmin) return;

        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { UpdateStatusMessage = "Chưa kết nối tới Client."; return; }
            UpdateStatusMessage = "Đang truyền gói cập nhật qua HTTPS trên Radmin VPN và kiểm tra SHA-256...";

            var fields = new Dictionary<string, string>
            {
                ["version"] = SelectedUpdateVersion.Trim(),
                ["expectedSha256"] = SelectedUpdateSha256.Trim(),
                ["releaseNotes"] = SelectedUpdateNotes.Trim()
            };

            var resp = await radmin.UploadFileMultipartAsync<StagedUpdateInfoDto>(
                "/api/admin/updates/stage", SelectedUpdateZipPath, fields);

            UpdateStatusMessage = resp.Success && resp.Data is not null
                ? $"Tải & xác minh SHA-256 thành công cho v{resp.Data.Version}! Nhấn 'Áp dụng cập nhật' để cài đặt."
                : $"Tải gói thất bại [{resp.ErrorCode}]: {resp.Message}";

            if (resp.Success) await RefreshUpdateStatusAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task ApplyStagedUpdateAsync()
    {
        var confirm = MessageBox.Show(
            "Áp dụng gói cập nhật đang chờ trên máy Client?\nServer & Client sẽ tự khởi động lại trong vài giây (giữ nguyên chứng thư TLS, DB và ghép nối).",
            "Xác nhận cập nhật ứng dụng từ xa",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { UpdateStatusMessage = "Chưa kết nối tới Client."; return; }
            var resp = await _networkService.PostAsync<object, ApplyUpdateResponseDto>("/api/admin/updates/apply", new { });
            UpdateStatusMessage = resp.Success && resp.Data is not null
                ? resp.Data.Message + " (SignalR sẽ tự động kết nối lại sau khi Client khởi động xong.)"
                : $"Áp dụng thất bại [{resp.ErrorCode}]: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task CancelStagedUpdateAsync()
    {
        if (_networkService is not RadminVpnNetworkService radmin) return;
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { UpdateStatusMessage = "Chưa kết nối tới Client."; return; }
            var resp = await radmin.DeleteAsync<object>("/api/admin/updates/stage");
            UpdateStatusMessage = resp.Success ? resp.Message : $"Hủy thất bại: {resp.Message}";
            await RefreshUpdateStatusAsync();
        }
        finally { IsBusy = false; }
    }

    private void AddScheduleRule()
    {
        if (!TimeOnly.TryParse(NewRuleStartText.Trim(), out var start) ||
            !TimeOnly.TryParse(NewRuleEndText.Trim(), out var end) ||
            end <= start)
        {
            PolicyStatusMessage = "Khung giờ không hợp lệ (định dạng HH:mm, giờ kết thúc phải sau giờ bắt đầu).";
            return;
        }

        var label = string.IsNullOrWhiteSpace(NewRuleLabel) ? (NewRuleIsStudy ? "Giờ học tập" : "Giờ giải trí") : NewRuleLabel.Trim();
        ScheduleRules.Add(new DailyScheduleRuleDto(NewRuleDay, start, end, label, NewRuleIsStudy));
        PolicyStatusMessage = $"Đã thêm khung giờ {NewRuleDay} {start:HH:mm}–{end:HH:mm} ({label}). Hãy bấm 'Lưu chính sách' để áp dụng xuống Client.";
    }

    private void RemoveSelectedScheduleRule()
    {
        if (SelectedScheduleRule is null) return;
        ScheduleRules.Remove(SelectedScheduleRule);
        PolicyStatusMessage = "Đã xóa khung giờ khỏi danh sách. Hãy bấm 'Lưu chính sách' để cập nhật xuống Client.";
    }

    private async Task SaveScreenTimePolicyAsync()
    {
        if (!int.TryParse(DailyLimitMinutesText.Trim(), out var limit) || !int.TryParse(WarningMinutesText.Trim(), out var warn))
        {
            PolicyStatusMessage = "Giới hạn phút và cảnh báo phải là số nguyên hợp lệ.";
            return;
        }

        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue)
            {
                PolicyStatusMessage = "Chưa tìm thấy thiết bị Client. Hãy bấm 'Đăng ký máy Client này' trên máy Windows 10 rồi thử lại.";
                return;
            }

            var body = new UpdateScreenTimePolicyRequestDto(ScreenTimeEnabled, limit, warn, ScheduleRules.ToList());
            var resp = await _networkService.PostAsync<UpdateScreenTimePolicyRequestDto, ScreenTimePolicyDto>(
                $"/api/policies/screen-time/{deviceId.Value}", body);
            PolicyStatusMessage = resp.Success
                ? $"Đã lưu & đẩy chính sách tới '{SelectedDevice?.DeviceName}' ({resp.Data?.DailyLimitMinutes} phút/ngày, {ScheduleRules.Count} khung giờ)."
                : $"Lưu thất bại [{resp.ErrorCode}]: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task PauseOrResumePolicyAsync(bool pause)
    {
        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue) { PolicyStatusMessage = "Chưa tìm thấy thiết bị Client để áp dụng."; return; }
            var resp = await _networkService.PostAsync<PausePolicyRequestDto, ScreenTimePolicyDto>(
                $"/api/policies/screen-time/{deviceId.Value}/pause",
                new PausePolicyRequestDto(pause, pause ? 60 : null, pause ? "Tạm dừng từ Admin" : "Khôi phục từ Admin"));
            PolicyStatusMessage = resp.Success
                ? resp.Message
                : resp.ErrorCode == "POLICY_NOT_FOUND"
                    ? $"Chưa có chính sách ban đầu cho '{SelectedDevice?.DeviceName}'. Hãy bấm 'Lưu chính sách' trước!"
                    : $"Thất bại: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task ExtendScreenTimeAsync(int extraMinutes)
    {
        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue) { PolicyStatusMessage = "Chưa tìm thấy thiết bị Client để gia hạn."; return; }
            var resp = await _networkService.PostAsync<ExtendScreenTimeRequestDto, ScreenTimePolicyDto>(
                $"/api/policies/screen-time/{deviceId.Value}/extend",
                new ExtendScreenTimeRequestDto(extraMinutes, "Gia hạn từ Admin"));
            if (resp.Success && resp.Data is not null) DailyLimitMinutesText = resp.Data.DailyLimitMinutes.ToString();
            PolicyStatusMessage = resp.Success
                ? resp.Message
                : resp.ErrorCode == "POLICY_NOT_FOUND"
                    ? $"Chưa có chính sách ban đầu cho '{SelectedDevice?.DeviceName}'. Hãy bấm 'Lưu chính sách' trước!"
                    : $"Thất bại: {resp.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task ScanAppsAsync()
    {
        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue) { PolicyStatusMessage = "Chưa tìm thấy thiết bị Client để quét ứng dụng."; return; }
            var resp = await _networkService.PostAsync<object, AppScanResultDto>($"/api/policies/apps/{deviceId.Value}/scan", new { });
            if (!resp.Success || resp.Data is null) { PolicyStatusMessage = $"Quét thất bại: {resp.Message}"; return; }

            RunOnUiThread(() =>
            {
                AppPolicies.Clear();
                foreach (var p in resp.Data.Policies) AppPolicies.Add(p);
                PolicyStatusMessage = $"Đã quét {resp.Data.TotalInstalledCount} ứng dụng trên '{SelectedDevice?.DeviceName}' ({resp.Data.NewlyDetectedCount} ứng dụng mới).";
            });
        }
        finally { IsBusy = false; }
    }

    private async Task UpdateSelectedAppAsync(bool toggleRestrict)
    {
        if (SelectedAppPolicy is null) return;
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { PolicyStatusMessage = "Chưa kết nối Client."; return; }
            var target = SelectedAppPolicy;
            var newRestricted = toggleRestrict ? !target.IsRestricted : target.IsRestricted;
            var body = new UpdateAppPolicyRequestDto(SelectedAppCategory, newRestricted, ClearNewFlag: true);
            var resp = await _networkService.PostAsync<UpdateAppPolicyRequestDto, AppPolicyDto>(
                $"/api/policies/apps/{target.DeviceId}/{target.Id}", body);
            PolicyStatusMessage = resp.Success ? resp.Message : $"Thất bại [{resp.ErrorCode}]: {resp.Message}";
            await ScanAppsAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task SendNotificationAsync()
    {
        if (string.IsNullOrWhiteSpace(NotificationTitle) || string.IsNullOrWhiteSpace(NotificationMessage))
        {
            SupportPanelMessage = "Vui lòng nhập đầy đủ tiêu đề và nội dung thông báo.";
            return;
        }

        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue) { SupportPanelMessage = "Chưa tìm thấy thiết bị Client để gửi thông báo."; return; }
            var resp = await _networkService.PostAsync<SendNotificationRequestDto, NotificationDto>(
                "/api/notifications",
                new SendNotificationRequestDto(deviceId.Value, NotificationTitle.Trim(), NotificationMessage.Trim()));
            SupportPanelMessage = resp.Success ? resp.Message : $"Gửi thất bại: {resp.Message}";
            if (resp.Success) { NotificationTitle = string.Empty; NotificationMessage = string.Empty; }
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshSupportRequestsAsync()
    {
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { SupportPanelMessage = "Chưa kết nối Client."; return; }
            await EnsureRealtimeConnectedAsync();
            var resp = await _networkService.GetAsync<IReadOnlyList<SupportRequestDto>>("/api/support-requests");
            if (!resp.Success || resp.Data is null) { SupportPanelMessage = $"Lỗi tải yêu cầu: {resp.Message}"; return; }
            RunOnUiThread(() =>
            {
                SupportRequests.Clear();
                foreach (var r in resp.Data) SupportRequests.Add(r);

                var active = resp.Data.FirstOrDefault(r => r.SessionState == SupportSessionState.Active);
                if (active is not null)
                {
                    _activeSupportRequestId = active.Id;
                    _activeSupportDeviceId = active.DeviceId;
                    HasActiveSupportSession = true;
                    if (SupportScreenImage is null)
                    {
                        SupportViewerStatus = $"Phiên '{active.Subject}' đang Active (SignalR: {ConnectionStateText}) — đang chờ khung hình từ Client...";
                    }
                }
                else
                {
                    _activeSupportRequestId = null;
                    _activeSupportDeviceId = null;
                    HasActiveSupportSession = false;
                }
            });
        }
        finally { IsBusy = false; }
    }

    private async Task InviteRemoteControlAsync()
    {
        IsBusy = true;
        try
        {
            var deviceId = await ResolveTargetClientDeviceIdAsync();
            if (!deviceId.HasValue)
            {
                SupportPanelMessage = "Chưa tìm thấy thiết bị Client đang ghép nối.";
                return;
            }

            await EnsureRealtimeConnectedAsync();
            var req = new AdminInitiateSupportRequestDto(
                deviceId.Value,
                "Hỗ trợ & điều khiển từ xa (UltraViewer Mode)",
                "Admin mời mở phiên xem màn hình và điều khiển chuột/bàn phím hỗ trợ. Vui lòng bấm Chấp thuận trên hộp thoại.");
            var resp = await _networkService.PostAsync<AdminInitiateSupportRequestDto, SupportRequestDto>(
                "/api/support-requests/admin-invite", req);

            SupportPanelMessage = resp.Success
                ? resp.Message
                : $"Không thể gửi lời mời điều khiển từ xa: {resp.Message}";

            await RefreshSupportRequestsAsync();
            if (resp.Success && resp.Data is not null)
            {
                RunOnUiThread(() =>
                {
                    SelectedSupportRequest = SupportRequests.FirstOrDefault(r => r.Id == resp.Data.Id);
                    SupportViewerStatus = "Đã gửi lời mời điều khiển từ xa — đang chờ người dùng Client bấm Chấp thuận trên hộp thoại...";
                });
            }
        }
        finally { IsBusy = false; }
    }

    public async Task SendRemoteInputAsync(
        RemoteInputEventType eventType,
        double normalizedX,
        double normalizedY,
        int wheelDelta = 0,
        ushort virtualKeyCode = 0)
    {
        if (!RemoteControlInputEnabled || !HasActiveSupportSession) return;
        if (!_activeSupportRequestId.HasValue || !_activeSupportDeviceId.HasValue) return;
        if (_networkService is not RadminVpnNetworkService radmin) return;

        try
        {
            var cmd = new RemoteInputCommandDto(
                _activeSupportRequestId.Value,
                _activeSupportDeviceId.Value,
                eventType,
                normalizedX,
                normalizedY,
                wheelDelta,
                virtualKeyCode);
            // Dùng SendAsync không chặn khứ hồi để thao tác chuột & phím phản hồi tức thì
            await radmin.TrySendHubAsync("SendRemoteInput", cmd);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Gửi lệnh điều khiển từ xa thất bại: {Error}", ex.Message);
        }
    }

    private async Task ApplySelectedStreamQualityAsync()
    {
        if (!HasActiveSupportSession || !_activeSupportRequestId.HasValue || !_activeSupportDeviceId.HasValue)
        {
            return;
        }
        if (_networkService is not RadminVpnNetworkService radmin)
        {
            return;
        }

        var (fps, width, quality) = SelectedStreamQualityPreset switch
        {
            var s when s.Contains("24 FPS", StringComparison.Ordinal) => (24, 854, 38),
            var s when s.Contains("15 FPS", StringComparison.Ordinal) => (15, 1152, 54),
            var s when s.Contains("10 FPS", StringComparison.Ordinal) => (10, 1280, 68),
            _ => (20, 960, 44)
        };

        try
        {
            await radmin.TryInvokeHubAsync(
                "UpdateSupportQuality",
                new SupportStreamQualityDto(_activeSupportRequestId.Value, _activeSupportDeviceId.Value, fps, width, quality));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không thể đổi mức FPS trực tiếp: {Error}", ex.Message);
        }
    }

    private void OpenRemoteControlWindow()
    {
        RunOnUiThread(() =>
        {
            if (_remoteControlWindow is { IsLoaded: true })
            {
                if (_remoteControlWindow.WindowState == WindowState.Minimized)
                {
                    _remoteControlWindow.WindowState = WindowState.Normal;
                }
                _remoteControlWindow.Activate();
                return;
            }

            _remoteControlWindow = new Views.RemoteControlWindow(this);
            _remoteControlWindow.Closed += (_, _) => _remoteControlWindow = null;
            _remoteControlWindow.Show();
        });
    }

    public async Task EndActiveSupportSessionAsync()
    {
        var targetId = _activeSupportRequestId ?? SelectedSupportRequest?.Id;
        if (!targetId.HasValue) return;

        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) return;
            var resp = await _networkService.PostAsync<object, SupportRequestDto>(
                $"/api/support-requests/{targetId.Value}/end-session", new { });
            SupportPanelMessage = resp.Success ? resp.Message : $"Thất bại: {resp.Message}";
            RunOnUiThread(() =>
            {
                _activeSupportRequestId = null;
                _activeSupportDeviceId = null;
                HasActiveSupportSession = false;
                SupportScreenImage = null;
                SupportViewerStatus = "Đã kết thúc phiên chia sẻ & điều khiển màn hình.";
            });
            await RefreshSupportRequestsAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task RequestSupportSessionAsync()
    {
        if (SelectedSupportRequest is null) return;
        IsBusy = true;
        try
        {
            if (!await EnsureAuthenticatedEndpointAsync()) { SupportPanelMessage = "Chưa kết nối Client."; return; }
            var signalrOk = await EnsureRealtimeConnectedAsync();
            var resp = await _networkService.PostAsync<object, SupportRequestDto>(
                $"/api/support-requests/{SelectedSupportRequest.Id}/request-session", new { });
            SupportPanelMessage = resp.Success
                ? (signalrOk ? resp.Message : $"{resp.Message} (Lưu ý: SignalR chưa kết nối, hãy kiểm tra mục Settings.)")
                : $"Thất bại: {resp.Message}";
            await RefreshSupportRequestsAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task EndSupportSessionAsync()
    {
        await EndActiveSupportSessionAsync();
    }

    private async Task<bool> EnsureAuthenticatedEndpointAsync()
    {
        if (!TryParsePort(out var port) || string.IsNullOrWhiteSpace(ClientVpnIp)) return false;
        var health = await _networkService.TestConnectionAsync(ClientVpnIp.Trim(), port);
        if (!health.IsReachable) return false;
        var token = await RefreshAccessTokenAsync(CancellationToken.None);
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (_networkService is RadminVpnNetworkService radmin) radmin.SetAccessToken(token);
        return true;
    }

    private async Task<bool> EnsureRealtimeConnectedAsync()
    {
        if (_networkService.CurrentState == ConnectionState.Connected)
        {
            return true;
        }

        if (!TryParsePort(out var port) || string.IsNullOrWhiteSpace(ClientVpnIp))
        {
            return false;
        }

        try
        {
            if (!await EnsureAuthenticatedEndpointAsync())
            {
                return false;
            }

            await _networkService.ConnectAsync(ClientVpnIp.Trim(), port);
            _logger.LogInformation("Admin đã tự động kết nối SignalR tới {Host}:{Port}.", ClientVpnIp.Trim(), port);
            return _networkService.CurrentState == ConnectionState.Connected;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không thể tự kết nối SignalR trên Admin: {Error}", ex.Message);
            return false;
        }
    }

    private async Task TestConnectionAsync()
    {
        if (!TryParsePort(out var port)) { DiagnosticMessage = "Cổng kết nối không hợp lệ (1–65535)."; return; }
        IsBusy = true;
        try
        {
            var host = ClientVpnIp.Trim();
            DiagnosticMessage = $"Đang kiểm tra kết nối tới {host}:{port}...";
            var result = await _networkService.TestConnectionAsync(host, port);
            var vpnNote = _vpnDetector.IsValidRadminVpnIpv4(host) || host == "127.0.0.1"
                ? string.Empty : " (Lưu ý: IP không nằm trong dải Radmin VPN 26.x.x.x.)";
            DiagnosticMessage = $"[{result.DiagnosticCode}] {result.Summary}{vpnNote}";
            if (result.IsReachable) { _profile.TargetHost = host; _profile.Port = port; await _configStore.SaveAsync(_profile); }
        }
        finally { IsBusy = false; }
    }

    private async Task PairDeviceAsync()
    {
        if (!TryParsePort(out var port)) { DiagnosticMessage = "Cổng kết nối không hợp lệ (1–65535)."; return; }
        if (string.IsNullOrWhiteSpace(PairingCodeInput)) { DiagnosticMessage = "Vui lòng nhập mã ghép nối dùng một lần được tạo trên Client."; return; }
        IsBusy = true;
        try
        {
            var host = ClientVpnIp.Trim();
            var health = await _networkService.TestConnectionAsync(host, port);
            if (!health.IsReachable) { DiagnosticMessage = $"[{health.DiagnosticCode}] {health.Summary}"; return; }

            var request = new CompletePairingRequestDto(
                PairingCodeInput.Trim(), Environment.MachineName, Environment.UserName,
                Environment.OSVersion.VersionString, LocalVpnIp == "Chưa phát hiện" ? host : LocalVpnIp, port);

            var response = await _networkService.PostAsync<CompletePairingRequestDto, CompletePairingResponseDto>("/api/pairing/complete", request);
            if (!response.Success || response.Data is null) { DiagnosticMessage = $"Ghép nối thất bại [{response.ErrorCode}]: {response.Message}"; return; }

            await _secretStore.SaveSecretAsync(SecretKeyDeviceId, response.Data.DeviceId.ToString());
            await _secretStore.SaveSecretAsync(SecretKeyDeviceToken, response.Data.DeviceToken);
            if (_networkService is RadminVpnNetworkService radminService) radminService.SetAccessToken(response.Data.AccessToken);

            _profile.TargetHost = host; _profile.Port = port; _profile.PairedDeviceId = response.Data.DeviceId;
            _profile.PairedDeviceName = $"{response.Data.DeviceName} ({response.Data.Role})"; _profile.LastConnectedAtUtc = DateTimeOffset.UtcNow;
            await _configStore.SaveAsync(_profile);

            PairingCodeInput = string.Empty;
            PairedDeviceSummary = $"Đã lưu thiết bị: {_profile.PairedDeviceName} ({host}:{port})";
            DiagnosticMessage = "Ghép nối thành công! Token đã được lưu an toàn trong Windows DPAPI.";
            _ = ResolveTargetClientDeviceIdAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task ConnectAsync()
    {
        if (!TryParsePort(out var port)) { DiagnosticMessage = "Cổng kết nối không hợp lệ (1–65535)."; return; }
        IsBusy = true;
        try
        {
            var host = ClientVpnIp.Trim();
            var health = await _networkService.TestConnectionAsync(host, port);
            if (!health.IsReachable) { DiagnosticMessage = $"[{health.DiagnosticCode}] {health.Summary}"; return; }
            var refreshed = await RefreshAccessTokenAsync(CancellationToken.None);
            if (string.IsNullOrWhiteSpace(refreshed)) { DiagnosticMessage = "Chưa có thông tin ghép nối hợp lệ."; return; }
            if (_networkService is RadminVpnNetworkService radminService) radminService.SetAccessToken(refreshed);
            await _networkService.ConnectAsync(host, port);
            _profile.TargetHost = host; _profile.Port = port; _profile.LastConnectedAtUtc = DateTimeOffset.UtcNow;
            await _configStore.SaveAsync(_profile);
            DiagnosticMessage = $"Đã kết nối HTTPS + SignalR tới {host}:{port}. Heartbeat đang hoạt động.";
            _ = ResolveTargetClientDeviceIdAsync();
        }
        catch (Exception ex) { DiagnosticMessage = $"Không thể mở SignalR: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    private async Task DisconnectAsync()
    {
        IsBusy = true;
        try
        {
            await _networkService.DisconnectAsync();
            RunOnUiThread(() => SupportScreenImage = null);
            DiagnosticMessage = "Đã ngắt kết nối SignalR an toàn.";
        }
        finally { IsBusy = false; }
    }

    private async Task ClearPairingAsync()
    {
        IsBusy = true;
        try
        {
            await _networkService.DisconnectAsync();
            await _secretStore.DeleteSecretAsync(SecretKeyDeviceId);
            await _secretStore.DeleteSecretAsync(SecretKeyDeviceToken);
            if (_networkService is RadminVpnNetworkService radminService) radminService.SetAccessToken(null);
            _configStore.Clear(); _profile = new SavedConnectionProfile();
            PairedDeviceSummary = "Chưa ghép nối thiết bị nào."; LastHeartbeatDisplay = "—";
            DiagnosticMessage = "Đã xóa thông tin ghép nối và token cục bộ khỏi Windows DPAPI.";
        }
        finally { IsBusy = false; }
    }

    private async Task<string?> RefreshAccessTokenAsync(CancellationToken cancellationToken)
    {
        var deviceIdText = await _secretStore.GetSecretAsync(SecretKeyDeviceId, cancellationToken);
        var deviceToken = await _secretStore.GetSecretAsync(SecretKeyDeviceToken, cancellationToken);
        if (!Guid.TryParse(deviceIdText, out var deviceId) || string.IsNullOrWhiteSpace(deviceToken)) return null;

        var response = await _networkService.PostAsync<TokenRequestDto, TokenResponseDto>(
            "/api/auth/token",
            new TokenRequestDto(deviceId, deviceToken, LocalVpnIp == "Chưa phát hiện" ? null : LocalVpnIp),
            cancellationToken);
        return response.Success ? response.Data?.AccessToken : null;
    }

    private bool TryParsePort(out int port) => int.TryParse(ServicePortText.Trim(), out port) && port >= 1 && port <= 65535;
    private void ToggleTheme() { _themeService.ToggleTheme(); ThemeButtonLabel = _themeService.IsDarkMode ? "Giao diện Sáng (Đỏ Trắng)" : "Giao diện Tối (Đỏ Đen)"; }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }
}
