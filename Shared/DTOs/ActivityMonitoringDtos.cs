namespace FamilyLaptopManager.Shared.DTOs;

/// <summary>
/// Bản ghi phiên mở/tắt máy và thời lượng hoạt động trên laptop Client.
/// </summary>
public sealed record DeviceSessionRecordDto(
    Guid Id,
    Guid DeviceId,
    DateTimeOffset BootTimeUtc,
    DateTimeOffset SessionStartUtc,
    DateTimeOffset? SessionEndUtc,
    double DurationMinutes,
    string EndReason);

/// <summary>
/// Bản ghi lịch sử các ứng dụng người dùng đã mở và tổng thời gian sử dụng trong ngày.
/// </summary>
public sealed record AppUsageRecordDto(
    Guid Id,
    Guid DeviceId,
    string LocalDate,
    string ProcessName,
    string ApplicationName,
    DateTimeOffset FirstOpenedAtUtc,
    DateTimeOffset LastActiveAtUtc,
    double DurationMinutes,
    int LaunchCount);

/// <summary>
/// Bản ghi tệp mới tải xuống trong thư mục Downloads (chỉ lưu tên tệp, đuôi, dung lượng, thời gian).
/// </summary>
public sealed record DownloadActivityRecordDto(
    Guid Id,
    Guid DeviceId,
    string FileName,
    string FileExtension,
    long FileSizeBytes,
    DateTimeOffset DetectedAtUtc);

/// <summary>
/// Client báo cáo sự kiện mở máy / cập nhật phiên / tắt máy.
/// </summary>
public sealed record ReportSessionEventRequestDto(
    Guid DeviceId,
    Guid SessionId,
    DateTimeOffset BootTimeUtc,
    DateTimeOffset SessionStartUtc,
    DateTimeOffset? SessionEndUtc,
    string EndReason);

/// <summary>
/// Một ứng dụng có cửa sổ hiển thị đang mở tại thời điểm ghi nhận.
/// </summary>
public sealed record ActiveAppSampleDto(
    string ProcessName,
    string ApplicationName,
    bool IsNewLaunch);

/// <summary>
/// Client gửi danh sách ứng dụng đang mở theo chu kỳ (chỉ ghi tên ứng dụng, không ghi mật khẩu/phím bấm).
/// </summary>
public sealed record ReportAppUsageBatchRequestDto(
    Guid DeviceId,
    string LocalDate,
    int SampleIntervalSeconds,
    IReadOnlyList<ActiveAppSampleDto> ActiveApps);

/// <summary>
/// Client báo cáo một tệp mới xuất hiện trong thư mục Downloads.
/// </summary>
public sealed record ReportDownloadRequestDto(
    Guid DeviceId,
    string FileName,
    string FileExtension,
    long FileSizeBytes,
    DateTimeOffset DetectedAtUtc);

/// <summary>
/// Báo cáo tổng hợp hoạt động máy Client (mở/tắt máy, tổng số giờ dùng, app đã mở, tệp tải xuống).
/// </summary>
public sealed record ActivityReportSummaryDto(
    Guid DeviceId,
    double TotalMinutesToday,
    double TotalHoursToday,
    double TotalMinutesInRange,
    double TotalHoursInRange,
    IReadOnlyList<DeviceSessionRecordDto> Sessions,
    IReadOnlyList<AppUsageRecordDto> AppUsages,
    IReadOnlyList<DownloadActivityRecordDto> Downloads,
    DateTimeOffset GeneratedAtUtc);

/// <summary>
/// Admin thiết lập hoặc đổi mật khẩu bảo vệ chống thoát app Client.
/// </summary>
public sealed record SetAdminExitPasswordRequestDto(
    string NewPassword);

/// <summary>
/// Chính sách mật khẩu bảo vệ thoát app Client (CHỈ truyền giá trị băm salted SHA-256, tuyệt đối không văn bản thuần).
/// </summary>
public sealed record AdminExitPasswordPolicyDto(
    bool IsPasswordConfigured,
    string? PasswordHash,
    DateTimeOffset? UpdatedAtUtc,
    string? UpdatedByAdmin);

/// <summary>
/// Kiểm tra mật khẩu Admin khi người dùng muốn thoát Client hoặc thay đổi tùy chọn nhạy cảm.
/// </summary>
public sealed record VerifyExitPasswordRequestDto(
    string Password,
    string ActionContext);

public sealed record VerifyExitPasswordResponseDto(
    bool Verified,
    string Message);
