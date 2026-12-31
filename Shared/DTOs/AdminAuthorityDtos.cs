using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Cấu hình vận hành của Client do Admin quản lý từ xa (lưu trong AppSettings theo DeviceId).
/// </summary>
public sealed record ClientRemoteConfigDto(
    Guid DeviceId,
    int HeartbeatIntervalSeconds,
    int TelemetryIntervalSeconds,
    bool AllowOfflinePolicyEnforcement,
    bool AutoNotifyPolicyChanges,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedByAdmin);

/// <summary>
/// Yêu cầu Admin cập nhật cấu hình từ xa cho Client.
/// </summary>
public sealed record UpdateClientRemoteConfigRequestDto(
    int HeartbeatIntervalSeconds,
    int TelemetryIntervalSeconds,
    bool AllowOfflinePolicyEnforcement,
    bool AutoNotifyPolicyChanges);

/// <summary>
/// Báo cáo kết quả thực thi chính sách mà Client gửi ngược về Admin sau khi xác thực và áp dụng.
/// </summary>
public sealed record PolicyExecutionResultDto(
    Guid DeviceId,
    PolicyType PolicyType,
    bool AppliedSuccessfully,
    string Summary,
    string? ErrorCode = null,
    DateTimeOffset? ExecutedAtUtc = null);

/// <summary>
/// Phản hồi khi Admin khôi phục quyền quản lý cho một thiết bị đã bị thu hồi trước đó.
/// </summary>
public sealed record RestoreDeviceResponseDto(
    Guid DeviceId,
    string DeviceName,
    string NewDeviceToken,
    int TokenVersion,
    DateTimeOffset RestoredAtUtc);
