using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Sự kiện lệnh bảo trì từ xa đẩy xuống Client qua SignalR.
/// Lệnh LockScreen/Restart/Shutdown luôn yêu cầu xác nhận an toàn từ người dùng Client.
/// </summary>
public sealed record RemoteActionBroadcastDto(
    Guid ActionId,
    Guid TargetDeviceId,
    RemoteActionType ActionType,
    bool RequiresUserConfirmation,
    string RequestedByAdmin,
    string? Reason,
    DateTimeOffset RequestedAtUtc);

/// <summary>
/// Phản hồi từ Client sau khi người dùng xác nhận hoặc từ chối lệnh từ xa.
/// </summary>
public sealed record RemoteActionDecisionDto(
    Guid ActionId,
    Guid DeviceId,
    RemoteActionType ActionType,
    bool AcceptedByUser,
    bool ExecutedSuccessfully,
    string Message,
    DateTimeOffset DecidedAtUtc);

/// <summary>
/// Khung hình chia sẻ màn hình CHỈ được gửi khi phiên hỗ trợ ở trạng thái Active
/// (sau khi người dùng Client bấm Chấp thuận và có chỉ báo đỏ hiển thị rõ ràng).
/// </summary>
public sealed record SupportScreenFrameDto(
    Guid SupportRequestId,
    Guid DeviceId,
    int Width,
    int Height,
    string JpegBase64,
    DateTimeOffset CapturedAtUtc);

/// <summary>
/// Trạng thái thời gian sử dụng Screen Time thực tế trong ngày trên Client.
/// </summary>
public sealed record ScreenTimeUsageStatusDto(
    Guid DeviceId,
    string LocalDate,
    int UsedMinutesToday,
    int DailyLimitMinutes,
    int RemainingMinutes,
    bool IsPolicyEnabled,
    bool IsPaused,
    bool IsWarningActive,
    bool IsLimitReached,
    string? ActiveScheduleLabel,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Gói thông báo cập nhật chính sách gửi từ Server xuống Client qua SignalR.
/// </summary>
public sealed record PolicyUpdatedEventDto(
    PolicyType PolicyType,
    Guid DeviceId,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Lệnh điều khiển chuột/bàn phím từ xa gửi từ Admin sang Client.
/// CHỈ được phép thực thi khi phiên hỗ trợ ở trạng thái Active (Client đã bấm Chấp thuận và hiện thanh chỉ báo đỏ).
/// </summary>
public sealed record RemoteInputCommandDto(
    Guid SupportRequestId,
    Guid TargetDeviceId,
    RemoteInputEventType EventType,
    double NormalizedX = 0,
    double NormalizedY = 0,
    int WheelDelta = 0,
    ushort VirtualKeyCode = 0);

/// <summary>
/// Yêu cầu Admin chủ động gửi lời mời mở phiên hỗ trợ &amp; điều khiển từ xa (vẫn BẮT BUỘC Client chấp thuận).
/// </summary>
public sealed record AdminInitiateSupportRequestDto(
    Guid DeviceId,
    string Subject,
    string? Description = null);

/// <summary>
/// Tùy chỉnh trực tiếp tốc độ khung hình (FPS) và độ nét khi đang điều khiển từ xa (giống UltraViewer).
/// </summary>
public sealed record SupportStreamQualityDto(
    Guid SupportRequestId,
    Guid TargetDeviceId,
    int TargetFps,
    int MaxWidthPx,
    int JpegQuality);
