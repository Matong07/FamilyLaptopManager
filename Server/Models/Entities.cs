using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Server.Models;

/// <summary>
/// Thiết bị đã được ghép nối và cấp định danh riêng.
/// Không lưu mật khẩu hay token dạng văn bản thuần — chỉ lưu giá trị băm.
/// </summary>
public sealed class PairedDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DeviceName { get; set; } = string.Empty;
    public string WindowsUserName { get; set; } = string.Empty;
    public string OperatingSystem { get; set; } = string.Empty;
    public DeviceRole Role { get; set; } = DeviceRole.Client;
    public DeviceStatus Status { get; set; } = DeviceStatus.Offline;
    public string LastKnownVpnIp { get; set; } = string.Empty;
    public int ServicePort { get; set; } = 5443;

    /// <summary>
    /// Giá trị băm (salted SHA-256) của token thiết bị hiện hành.
    /// </summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Phiên bản token hiện hành; tăng mỗi khi xoay vòng hoặc thu hồi token để vô hiệu ngay JWT cũ.
    /// </summary>
    public int TokenVersion { get; set; } = 1;

    /// <summary>
    /// Lý do thu hồi quyền (nếu thiết bị đã bị thu hồi).
    /// </summary>
    public string? RevocationReason { get; set; }

    /// <summary>
    /// Dấu vân tay chứng thư thiết bị (nếu sử dụng mTLS ở giai đoạn mở rộng).
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    public bool IsPaired { get; set; } = true;
    public bool IsRevoked { get; set; }
    public DateTimeOffset PairedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public DateTimeOffset? LastSeenAtUtc { get; set; }
    public DateTimeOffset? LastUpdatedAtUtc { get; set; }

    public ICollection<DeviceTelemetryRecord> TelemetryRecords { get; set; } = new List<DeviceTelemetryRecord>();
    public ICollection<ScreenTimePolicy> ScreenTimePolicies { get; set; } = new List<ScreenTimePolicy>();
    public ICollection<AppPolicyRule> AppPolicies { get; set; } = new List<AppPolicyRule>();
    public ICollection<NotificationMessage> Notifications { get; set; } = new List<NotificationMessage>();
    public ICollection<SupportRequest> SupportRequests { get; set; } = new List<SupportRequest>();
}

/// <summary>
/// Bản ghi lịch sử thông số phần cứng (CPU, RAM, ổ đĩa, pin, uptime).
/// </summary>
public sealed class DeviceTelemetryRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public double CpuUsagePercent { get; set; }
    public double RamUsedMb { get; set; }
    public double RamTotalMb { get; set; }
    public double DiskFreeGb { get; set; }
    public double DiskTotalGb { get; set; }
    public double? BatteryPercent { get; set; }
    public bool? IsCharging { get; set; }
    public long UptimeSeconds { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Chính sách giới hạn thời gian sử dụng và lịch theo ngày.
/// </summary>
public sealed class ScreenTimePolicy
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public bool IsEnabled { get; set; }
    public int DailyLimitMinutes { get; set; } = 120;
    public int WarningBeforeMinutes { get; set; } = 15;
    public bool IsPaused { get; set; }
    public DateTimeOffset? PausedUntilUtc { get; set; }

    /// <summary>
    /// JSON chứa danh sách DailyScheduleRuleDto theo ngày trong tuần.
    /// </summary>
    public string ScheduleRulesJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Chính sách phân loại và hạn chế ứng dụng.
/// </summary>
public sealed class AppPolicyRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public string ApplicationName { get; set; } = string.Empty;
    public string? Publisher { get; set; }
    public string? InstallLocation { get; set; }
    public AppCategory Category { get; set; } = AppCategory.Uncategorized;
    public bool IsRestricted { get; set; }
    public bool IsNewApplication { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Thông báo văn bản gửi từ Admin tới Client.
/// </summary>
public sealed class NotificationMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TargetDeviceId { get; set; }
    public PairedDevice? TargetDevice { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReadAtUtc { get; set; }
}

/// <summary>
/// Yêu cầu hỗ trợ kỹ thuật từ Client lên Admin.
/// </summary>
public sealed class SupportRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public string Subject { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public SupportRequestStatus Status { get; set; } = SupportRequestStatus.Open;
    public SupportSessionState SessionState { get; set; } = SupportSessionState.None;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}

/// <summary>
/// Nhật ký quản trị — lưu mọi thao tác nhạy cảm, đăng nhập, ghép nối, thay đổi chính sách và từ chối quyền.
/// </summary>
public sealed class AuditLogEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AuditEventType EventType { get; set; }
    public AuditStatus Status { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public Guid? DeviceId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? Details { get; set; }
    public string? SourceIp { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Phiên ghép nối dùng một lần (chỉ lưu bản băm của mã ghép nối, có thời hạn và giới hạn số lần nhập sai).
/// </summary>
public sealed class PairingSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CodeHash { get; set; } = string.Empty;
    public DeviceRole TargetRole { get; set; } = DeviceRole.Admin;
    public string? Label { get; set; }
    public string CreatedByActor { get; set; } = string.Empty;
    public string? CreatedByIp { get; set; }
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public bool IsUsed { get; set; }
    public bool IsInvalidated { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? UsedAtUtc { get; set; }
    public Guid? PairedDeviceId { get; set; }
}

/// <summary>
/// Bản ghi phiên mở/tắt máy và thời gian sử dụng trên laptop Client.
/// </summary>
public sealed class DeviceSessionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public DateTimeOffset BootTimeUtc { get; set; }
    public DateTimeOffset SessionStartUtc { get; set; }
    public DateTimeOffset? SessionEndUtc { get; set; }
    public DateTimeOffset LastUpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string EndReason { get; set; } = "Running";
}

/// <summary>
/// Bản ghi tổng hợp ứng dụng đã mở theo ngày (chỉ lưu tên tiến trình/ứng dụng, số lần mở và tổng phút).
/// </summary>
public sealed class AppUsageRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public string LocalDate { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ApplicationName { get; set; } = string.Empty;
    public DateTimeOffset FirstOpenedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActiveAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public double TotalSeconds { get; set; }
    public int LaunchCount { get; set; } = 1;
}

/// <summary>
/// Bản ghi tệp mới tải xuống trong thư mục Downloads (metadata tệp, không đọc nội dung tệp).
/// </summary>
public sealed class DownloadActivityRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public string FileName { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public DateTimeOffset DetectedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Bản ghi lịch sử tên miền trình duyệt &amp; phát hiện tên miền cảnh báo web đỏ đen (đã loại bỏ query string/token nhạy cảm).
/// </summary>
public sealed class WebVisitRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public string BrowserName { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string SafeUrl { get; set; } = string.Empty;
    public string PageTitle { get; set; } = string.Empty;
    public int VisitCount { get; set; } = 1;
    public DateTimeOffset VisitedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsFlaggedGambling { get; set; }
    public string? FlagReason { get; set; }
    public string Source { get; set; } = "BrowserHistory";
}

/// <summary>
/// Chính sách An toàn Web do Admin thiết lập (minh bạch trên Client).
/// </summary>
public sealed class WebSafetyPolicy
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public PairedDevice? Device { get; set; }

    public bool MonitoringEnabled { get; set; } = true;
    public bool GamblingDetectionEnabled { get; set; } = true;
    public bool DnsCacheCheckEnabled { get; set; } = true;
    public bool BlockWithHostsEnabled { get; set; }
    public string CustomBlockedDomainsJson { get; set; } = "[]";
    public string CustomKeywordsJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Cặp cấu hình ứng dụng không nhạy cảm được lưu bền vững trong SQLite.
/// Tuyệt đối không dùng bảng này cho mật khẩu hoặc token văn bản thuần.
/// </summary>
public sealed class AppSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
