namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Yêu cầu hỗ trợ kỹ thuật mới do người dùng Client gửi lên Admin.
/// </summary>
public sealed record CreateSupportRequestDto(
    string Subject,
    string Description);

/// <summary>
/// Snapshot chính sách được lưu cache cục bộ trên Client để tiếp tục hiển thị an toàn khi mất mạng.
/// </summary>
public sealed record ClientPolicySnapshotDto(
    Guid DeviceId,
    ScreenTimePolicyDto? ScreenTimePolicy,
    IReadOnlyList<AppPolicyDto> AppPolicies,
    DateTimeOffset CachedAtUtc);
