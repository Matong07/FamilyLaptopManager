using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Yêu cầu tạo/cập nhật chính sách thời gian sử dụng (có thể khôi phục hoặc tạm dừng).
/// </summary>
public sealed record UpdateScreenTimePolicyRequestDto(
    bool IsEnabled,
    int DailyLimitMinutes,
    int WarningBeforeMinutes,
    IReadOnlyList<DailyScheduleRuleDto> Rules);

/// <summary>
/// Yêu cầu tạm dừng hoặc bật lại chính sách Screen Time.
/// </summary>
public sealed record PausePolicyRequestDto(
    bool IsPaused,
    int? DurationMinutes = null,
    string? Reason = null);

/// <summary>
/// Yêu cầu gia hạn thêm thời gian sử dụng trong ngày.
/// </summary>
public sealed record ExtendScreenTimeRequestDto(
    int ExtraMinutes,
    string? Reason = null);

/// <summary>
/// Thông tin ứng dụng đã cài đặt đọc hợp lệ từ Windows Registry.
/// </summary>
public sealed record InstalledAppInfoDto(
    string ApplicationName,
    string? Publisher,
    string? InstallLocation);

/// <summary>
/// Kết quả quét ứng dụng đã cài đặt và cảnh báo phần mềm mới phát hiện.
/// </summary>
public sealed record AppScanResultDto(
    int TotalInstalledCount,
    int NewlyDetectedCount,
    IReadOnlyList<AppPolicyDto> Policies,
    DateTimeOffset ScannedAtUtc);

/// <summary>
/// Yêu cầu cập nhật phân loại/hạn chế cho một ứng dụng (không cho phép hạn chế ứng dụng hệ thống).
/// </summary>
public sealed record UpdateAppPolicyRequestDto(
    AppCategory Category,
    bool IsRestricted,
    bool ClearNewFlag = true);
