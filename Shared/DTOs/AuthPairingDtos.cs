using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Yêu cầu tạo mã ghép nối dùng một lần (chỉ cho phép gọi cục bộ trên máy Client hoặc bởi Admin đã xác thực).
/// </summary>
public sealed record CreatePairingCodeRequestDto(
    DeviceRole TargetRole = DeviceRole.Admin,
    string? Label = null);

/// <summary>
/// Phản hồi chứa mã ghép nối dùng một lần (hiển thị trên màn hình để người dùng nhập sang máy còn lại).
/// Server chỉ lưu bản băm của mã này.
/// </summary>
public sealed record PairingCodeResponseDto(
    Guid PairingSessionId,
    string PairingCode,
    DeviceRole TargetRole,
    DateTimeOffset ExpiresAtUtc,
    int MaxAttempts);

/// <summary>
/// Yêu cầu hoàn tất ghép nối bằng mã dùng một lần.
/// </summary>
public sealed record CompletePairingRequestDto(
    string PairingCode,
    string DeviceName,
    string WindowsUserName,
    string OperatingSystem,
    string LastKnownVpnIp,
    int ServicePort = 5443,
    string? CertificateThumbprint = null);

/// <summary>
/// Phản hồi sau khi ghép nối thành công.
/// DeviceToken chỉ được trả về MỘT LẦN duy nhất — Client/Admin phải lưu bằng Windows DPAPI.
/// </summary>
public sealed record CompletePairingResponseDto(
    Guid DeviceId,
    string DeviceName,
    DeviceRole Role,
    string DeviceToken,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    DateTimeOffset PairedAtUtc);

/// <summary>
/// Yêu cầu cấp mới JWT access token bằng DeviceId và DeviceToken đã lưu trong DPAPI.
/// </summary>
public sealed record TokenRequestDto(
    Guid DeviceId,
    string DeviceToken,
    string? CurrentVpnIp = null);

/// <summary>
/// Phản hồi cấp JWT access token ngắn hạn.
/// </summary>
public sealed record TokenResponseDto(
    Guid DeviceId,
    DeviceRole Role,
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    int TokenVersion);

/// <summary>
/// Phản hồi xoay vòng (đổi) token thiết bị. Token và JWT cũ lập tức vô hiệu.
/// </summary>
public sealed record RotateTokenResponseDto(
    Guid DeviceId,
    string NewDeviceToken,
    int TokenVersion,
    DateTimeOffset RotatedAtUtc);

/// <summary>
/// Yêu cầu thu hồi quyền ghép nối/token của thiết bị.
/// </summary>
public sealed record RevokeDeviceRequestDto(
    string? Reason = null);

/// <summary>
/// Tham số lọc nhật ký quản trị (mục 7).
/// </summary>
public sealed record AuditLogFilterDto(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    AuditEventType? EventType = null,
    AuditStatus? Status = null,
    Guid? DeviceId = null,
    int Limit = 100);
