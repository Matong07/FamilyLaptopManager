namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Yêu cầu gửi thông báo văn bản từ Admin tới Client.
/// </summary>
public sealed record SendNotificationRequestDto(
    Guid TargetDeviceId,
    string Title,
    string Message);

/// <summary>
/// Quyết định chấp thuận hoặc từ chối phiên hỗ trợ từ xa do người dùng Client thực hiện.
/// </summary>
public sealed record SupportSessionConsentDto(
    bool Accepted,
    string? Note = null);
