using System.Text;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Logging;

namespace FamilyLaptopManager.Shared.Reporting;

/// <summary>
/// Tạo tệp báo cáo văn bản tổng hợp (.txt, chuẩn UTF-8 tiếng Việt) gộp toàn bộ:
/// - Lịch sử mở máy / tắt máy &amp; tổng thời gian sử dụng
/// - Cảnh báo Web Đỏ Đen / Cờ bạc (cả trình duyệt &amp; DNS Cache)
/// - Lịch sử duyệt web (đã cắt tham số URL nhạy cảm, không chứa mật khẩu/cookie)
/// - Danh sách ứng dụng đã mở &amp; thời lượng
/// - Lịch sử tệp tải xuống (Downloads)
/// - Nhật ký quản trị gần nhất
/// </summary>
public static class ConsolidatedReportFormatter
{
    public static string BuildTextReport(
        string deviceDisplayName,
        int daysWindow,
        ActivityReportSummaryDto? activity,
        WebSafetySummaryDto? webSafety,
        IReadOnlyList<AuditLogDto>? auditLogs,
        DateTimeOffset? generatedAtLocal = null)
    {
        var nowLocal = (generatedAtLocal ?? DateTimeOffset.Now).ToLocalTime();
        var sb = new StringBuilder(8192);

        sb.AppendLine("================================================================================");
        sb.AppendLine("              FAMILY LAPTOP MANAGER — BÁO CÁO SỬ DỤNG TỔNG HỢP (.TXT)");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Thiết bị Client   : {(string.IsNullOrWhiteSpace(deviceDisplayName) ? "Client" : deviceDisplayName)}");
        sb.AppendLine($"Thời điểm cập nhật: {nowLocal:dd/MM/yyyy HH:mm:ss} (giờ máy hiện tại)");
        sb.AppendLine($"Phạm vi thống kê  : {Math.Clamp(daysWindow, 1, 90)} ngày gần nhất");
        if (activity is not null)
        {
            sb.AppendLine($"Thời lượng hôm nay: {activity.TotalHoursToday:F2} giờ ({activity.TotalMinutesToday:F0} phút)");
            sb.AppendLine($"Tổng trong phạm vi: {activity.TotalHoursInRange:F2} giờ ({activity.Sessions.Count} phiên mở/tắt máy)");
            sb.AppendLine($"Ứng dụng / Tải về : {activity.AppUsages.Count} mục ứng dụng | {activity.Downloads.Count} tệp tải xuống");
        }
        if (webSafety is not null)
        {
            sb.AppendLine($"An toàn Web       : {webSafety.GamblingAlertCount} CẢNH BÁO WEB ĐỎ ĐEN / HẠN CHẾ | {webSafety.TotalVisits} lượt web ({webSafety.UniqueDomainsCount} tên miền)");
        }
        sb.AppendLine("================================================================================");
        sb.AppendLine();

        // 1. LỊCH SỬ MỞ MÁY / TẮT MÁY
        sb.AppendLine("[1] LỊCH SỬ MỞ MÁY / TẮT MÁY & THỜI LƯỢNG PHIÊN");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (activity is null || activity.Sessions.Count == 0)
        {
            sb.AppendLine("  (Chưa có dữ liệu phiên mở/tắt máy trong khoảng thời gian này.)");
        }
        else
        {
            foreach (var s in activity.Sessions)
            {
                var boot = s.BootTimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                var start = s.SessionStartUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                var end = s.SessionEndUtc.HasValue
                    ? s.SessionEndUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss")
                    : "Đang hoạt động";
                var hours = s.DurationMinutes / 60.0;
                sb.AppendLine($"  • Mở máy: {boot} | Bắt đầu: {start} | Tắt/Kết thúc: {end}");
                sb.AppendLine($"    Thời lượng: {s.DurationMinutes:F1} phút ({hours:F2} giờ) | Trạng thái: {s.EndReason}");
            }
        }
        sb.AppendLine();

        // 2. CẢNH BÁO WEB ĐỎ ĐEN / CỜ BẠC / HẠN CHẾ
        sb.AppendLine("[2] CẢNH BÁO WEB ĐỎ ĐEN / CỜ BẠC / TÊN MIỀN HẠN CHẾ");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (webSafety is null || webSafety.GamblingAlerts.Count == 0)
        {
            sb.AppendLine("  (Không phát hiện cảnh báo web đỏ đen / hạn chế nào trong khoảng thời gian này.)");
        }
        else
        {
            foreach (var a in webSafety.GamblingAlerts)
            {
                var time = a.VisitedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                sb.AppendLine($"  [!] {time} | Miền: {a.Domain} | Nguồn: {a.BrowserName} ({a.Source})");
                sb.AppendLine($"      Lý do: {a.FlagReason ?? "Cảnh báo hạn chế"} | Tiêu đề: {TrimForTxt(a.PageTitle, 140)}");
            }
        }
        sb.AppendLine();

        // 3. LỊCH SỬ DUYỆT WEB GẦN ĐÂY
        sb.AppendLine("[3] LỊCH SỬ DUYỆT WEB (ĐÃ CẮT BỎ THAM SỐ NHẠY CẢM)");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (webSafety is null || webSafety.RecentVisits.Count == 0)
        {
            sb.AppendLine("  (Chưa có lịch sử duyệt web trong khoảng thời gian này.)");
        }
        else
        {
            foreach (var v in webSafety.RecentVisits)
            {
                var time = v.VisitedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                var tag = v.IsFlaggedGambling ? " [CẢNH BÁO ĐỎ ĐEN]" : string.Empty;
                sb.AppendLine($"  • {time} | {v.BrowserName,-15} | {v.Domain} ({v.VisitCount} lượt){tag}");
                if (!string.IsNullOrWhiteSpace(v.PageTitle))
                {
                    sb.AppendLine($"    Tiêu đề: {TrimForTxt(v.PageTitle, 150)}");
                }
            }
        }
        sb.AppendLine();

        // 4. CÁC ỨNG DỤNG ĐÃ MỞ
        sb.AppendLine("[4] CÁC ỨNG DỤNG ĐÃ MỞ & THỜI GIAN SỬ DỤNG");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (activity is null || activity.AppUsages.Count == 0)
        {
            sb.AppendLine("  (Chưa có dữ liệu ứng dụng đã mở.)");
        }
        else
        {
            foreach (var app in activity.AppUsages)
            {
                sb.AppendLine($"  • [{app.LocalDate}] {app.ApplicationName} ({app.ProcessName}) — Mở {app.LaunchCount} lần — Tổng {app.DurationMinutes:F1} phút");
            }
        }
        sb.AppendLine();

        // 5. LỊCH SỬ TẢI XUỐNG (DOWNLOADS)
        sb.AppendLine("[5] LỊCH SỬ TẢI XUỐNG (THƯ MỤC DOWNLOADS)");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (activity is null || activity.Downloads.Count == 0)
        {
            sb.AppendLine("  (Chưa có tệp tải xuống nào được ghi nhận.)");
        }
        else
        {
            foreach (var dl in activity.Downloads)
            {
                var time = dl.DetectedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                var sizeText = dl.FileSizeBytes >= 1024 * 1024
                    ? $"{dl.FileSizeBytes / (1024.0 * 1024.0):F2} MB"
                    : $"{dl.FileSizeBytes / 1024.0:F1} KB";
                sb.AppendLine($"  • {time} | {dl.FileName} ({dl.FileExtension}) — {sizeText}");
            }
        }
        sb.AppendLine();

        // 6. NHẬT KÝ QUẢN TRỊ GẦN NHẤT
        sb.AppendLine("[6] NHẬT KÝ QUẢN TRỊ GẦN NHẤT (ACTIVITY LOGS)");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (auditLogs is null || auditLogs.Count == 0)
        {
            sb.AppendLine("  (Chưa có bản ghi nhật ký quản trị.)");
        }
        else
        {
            foreach (var log in auditLogs.Take(60))
            {
                var time = log.TimestampUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                sb.AppendLine($"  • {time} | [{log.EventType}/{log.Status}] {log.ActorName}: {SensitiveDataRedactor.Redact(log.Summary)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("================================================================================");
        sb.AppendLine("  Kết thúc báo cáo — Family Laptop Manager (Minh bạch • Không chứa mật khẩu)");
        sb.AppendLine("================================================================================");

        return sb.ToString();
    }

    private static string TrimForTxt(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        var cleaned = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return cleaned.Length <= maxLen ? cleaned : cleaned[..maxLen] + "...";
    }
}
