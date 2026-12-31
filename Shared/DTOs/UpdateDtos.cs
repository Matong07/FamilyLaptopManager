namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Thông tin gói cập nhật đã được tải lên Client và xác minh toàn vẹn SHA-256 + cấu trúc ZIP.
/// </summary>
public sealed record StagedUpdateInfoDto(
    string Version,
    string FileName,
    string Sha256,
    long FileSizeBytes,
    string StagedByAdmin,
    string? ReleaseNotes,
    DateTimeOffset StagedAtUtc);

/// <summary>
/// Trạng thái phiên bản hiện tại của Server/Client và gói cập nhật đang chờ (nếu có).
/// </summary>
public sealed record UpdateStatusResponseDto(
    string CurrentVersion,
    StagedUpdateInfoDto? StagedUpdate,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Kết quả kích hoạt áp dụng bản cập nhật an toàn trên máy Client.
/// </summary>
public sealed record ApplyUpdateResponseDto(
    string TargetVersion,
    string Sha256Verified,
    string Message,
    DateTimeOffset ScheduledAtUtc);
