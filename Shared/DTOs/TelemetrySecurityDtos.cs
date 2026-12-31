using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Thông tin tổng hợp phần cứng và định danh máy phục vụ Dashboard Admin (mục 3.1).
/// Luôn kèm CapturedAtUtc để không trình bày dữ liệu cũ như dữ liệu trực tiếp.
/// </summary>
public sealed record DeviceDashboardSnapshotDto(
    string DeviceName,
    string WindowsUserName,
    string OperatingSystem,
    string? LocalVpnIp,
    double CpuUsagePercent,
    double RamUsedMb,
    double RamTotalMb,
    double DiskFreeGb,
    double DiskTotalGb,
    bool IsDiskLowWarning,
    double? BatteryPercent,
    bool? IsCharging,
    long UptimeSeconds,
    DeviceStatus DeviceStatus,
    DateTimeOffset CapturedAtUtc);

/// <summary>
/// Tình trạng bảo mật và bảo trì cơ bản trên máy đích (mục 3.4).
/// </summary>
public sealed record SecurityStatusDto(
    string WindowsFirewallStatus,
    string MicrosoftDefenderStatus,
    string WindowsUpdateStatus,
    bool IsDiskLowWarning,
    double SystemDriveFreePercent,
    double SystemDriveFreeGb,
    string? Notes,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Yêu cầu thao tác bảo trì từ Admin (quét nhanh Defender, kiểm tra Update, hoặc yêu cầu Restart/Shutdown có xác nhận).
/// </summary>
public sealed record RemoteActionRequestDto(
    Guid TargetDeviceId,
    RemoteActionType ActionType,
    string? Reason = null);

/// <summary>
/// Kết quả tiếp nhận yêu cầu thao tác bảo trì (mọi lệnh Restart/Shutdown bắt buộc chờ xác nhận từ người dùng Client).
/// </summary>
public sealed record RemoteActionResponseDto(
    Guid ActionId,
    RemoteActionType ActionType,
    bool RequiresUserConfirmation,
    AuditStatus Status,
    string Message,
    DateTimeOffset RequestedAtUtc);
