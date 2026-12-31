using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Chuẩn phản hồi API thống nhất cho toàn hệ thống.
/// </summary>
public sealed record ApiResponse<T>(
    bool Success,
    string Message,
    T? Data,
    string? ErrorCode = null,
    DateTimeOffset? TimestampUtc = null)
{
    public static ApiResponse<T> Ok(T data, string message = "OK") =>
        new(true, message, data, null, DateTimeOffset.UtcNow);

    public static ApiResponse<T> Fail(string message, string errorCode = "ERROR") =>
        new(false, message, default, errorCode, DateTimeOffset.UtcNow);
}

/// <summary>
/// Thông tin trạng thái kết nối và giao diện mạng VPN cục bộ.
/// </summary>
public sealed record VpnInterfaceInfoDto(
    string InterfaceName,
    string Description,
    string IpAddress,
    string SubnetMask,
    bool IsUp,
    bool IsRadminVpn);

/// <summary>
/// Phản hồi kiểm tra sức khỏe tối thiểu từ Server (/api/health).
/// Không tiết lộ thông tin bí mật khi chưa xác thực.
/// </summary>
public sealed record HealthCheckResponseDto(
    string ServiceName,
    string Version,
    string Status,
    NetworkTransportMode TransportMode,
    bool DatabaseReady,
    bool VpnInterfaceDetected,
    DateTimeOffset ServerTimeUtc);

/// <summary>
/// Thông tin định danh thiết bị đã ghép nối.
/// </summary>
public sealed record DeviceInfoDto(
    Guid Id,
    string DeviceName,
    string WindowsUserName,
    string OperatingSystem,
    DeviceRole Role,
    DeviceStatus Status,
    string LastKnownVpnIp,
    int ServicePort,
    bool IsPaired,
    DateTimeOffset PairedAtUtc,
    DateTimeOffset? LastSeenAtUtc,
    DateTimeOffset? LastUpdatedAtUtc);

/// <summary>
/// Yêu cầu Admin đặt lại tên gợi nhớ cho thiết bị (ví dụ: "Laptop Em Minh") để dễ nhận diện.
/// </summary>
public sealed record RenameDeviceRequestDto(string NewDeviceName);

/// <summary>
/// Dữ liệu phần cứng và trạng thái thiết bị (luôn kèm thời điểm đo LastCapturedAtUtc
/// để không trình bày dữ liệu cũ như dữ liệu trực tiếp).
/// </summary>
public sealed record TelemetrySnapshotDto(
    Guid DeviceId,
    double CpuUsagePercent,
    double RamUsedMb,
    double RamTotalMb,
    double DiskFreeGb,
    double DiskTotalGb,
    double? BatteryPercent,
    bool? IsCharging,
    long UptimeSeconds,
    DeviceStatus DeviceStatus,
    DateTimeOffset CapturedAtUtc);

/// <summary>
/// Quy tắc khung giờ sử dụng theo ngày trong tuần.
/// </summary>
public sealed record DailyScheduleRuleDto(
    DayOfWeek DayOfWeek,
    TimeOnly StartTime,
    TimeOnly EndTime,
    string Label,
    bool IsStudyTime);

/// <summary>
/// Chính sách thời gian sử dụng (Screen Time).
/// </summary>
public sealed record ScreenTimePolicyDto(
    Guid Id,
    Guid DeviceId,
    bool IsEnabled,
    int DailyLimitMinutes,
    int WarningBeforeMinutes,
    bool IsPaused,
    DateTimeOffset? PausedUntilUtc,
    IReadOnlyList<DailyScheduleRuleDto> Rules,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Chính sách ứng dụng đã cài đặt trên Client.
/// </summary>
public sealed record AppPolicyDto(
    Guid Id,
    Guid DeviceId,
    string ApplicationName,
    string? Publisher,
    string? InstallLocation,
    AppCategory Category,
    bool IsRestricted,
    bool IsNewApplication,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Thông báo văn bản gửi từ Admin đến Client.
/// </summary>
public sealed record NotificationDto(
    Guid Id,
    Guid TargetDeviceId,
    string Title,
    string Message,
    string SenderName,
    bool IsRead,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Yêu cầu hỗ trợ kỹ thuật gửi từ Client lên Admin.
/// </summary>
public sealed record SupportRequestDto(
    Guid Id,
    Guid DeviceId,
    string Subject,
    string Description,
    SupportRequestStatus Status,
    SupportSessionState SessionState,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>
/// Bản ghi nhật ký quản trị (không chứa bí mật).
/// </summary>
public sealed record AuditLogDto(
    Guid Id,
    AuditEventType EventType,
    AuditStatus Status,
    string ActorName,
    Guid? DeviceId,
    string Summary,
    string? Details,
    string? SourceIp,
    DateTimeOffset TimestampUtc);

/// <summary>
/// Kết quả kiểm tra kết nối mạng giữa Admin và Client qua Radmin VPN.
/// </summary>
public sealed record ConnectionDiagnosticResultDto(
    bool IsReachable,
    string TargetHost,
    int Port,
    NetworkTransportMode TransportMode,
    long? LatencyMs,
    bool TlsVerified,
    string Summary,
    string? DiagnosticCode,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Thông tin cấu hình kết nối an toàn để hiển thị trên UI (không chứa secret/token).
/// </summary>
public sealed record ConnectionConfigDto(
    NetworkTransportMode TransportMode,
    string TargetHost,
    int Port,
    bool RequireHttps,
    bool ValidateServerCertificate,
    int HeartbeatIntervalSeconds,
    int RequestTimeoutSeconds,
    string? LocalVpnIp,
    DateTimeOffset? LastConnectedAtUtc);
