using System.Net;
using System.Text.Json;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Reporting;
using FamilyLaptopManager.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quản lý báo cáo hoạt động minh bạch của thiết bị Client:
/// - Giờ mở máy / tắt máy &amp; tổng thời gian sử dụng
/// - Danh sách ứng dụng đã mở và thời lượng
/// - Danh sách tệp mới tải xuống trong thư mục Downloads (metadata)
/// - Chính sách mật khẩu Admin bảo vệ chống thoát app Client
/// </summary>
[ApiController]
[Route("api")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class ActivityReportsController(
    FamilyManagerDbContext dbContext,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    private const string ExitPasswordSettingKey = "admin.client_exit_password_policy";

    [HttpPost("activity/session")]
    public async Task<ActionResult<ApiResponse<DeviceSessionRecordDto>>> ReportSession(
        [FromBody] ReportSessionEventRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!CanWriteForDevice(request.DeviceId))
        {
            return Forbid();
        }

        var now = DateTimeOffset.UtcNow;
        var entity = await dbContext.DeviceSessions.FirstOrDefaultAsync(s => s.Id == request.SessionId, cancellationToken);
        if (entity is null)
        {
            entity = new DeviceSessionRecord
            {
                Id = request.SessionId == Guid.Empty ? Guid.NewGuid() : request.SessionId,
                DeviceId = request.DeviceId,
                BootTimeUtc = request.BootTimeUtc,
                SessionStartUtc = request.SessionStartUtc,
                SessionEndUtc = request.SessionEndUtc,
                EndReason = string.IsNullOrWhiteSpace(request.EndReason) ? "Running" : request.EndReason.Trim(),
                LastUpdatedAtUtc = now
            };
            dbContext.DeviceSessions.Add(entity);
        }
        else
        {
            entity.SessionEndUtc = request.SessionEndUtc ?? entity.SessionEndUtc;
            entity.EndReason = string.IsNullOrWhiteSpace(request.EndReason) ? entity.EndReason : request.EndReason.Trim();
            entity.LastUpdatedAtUtc = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var endRef = entity.SessionEndUtc ?? entity.LastUpdatedAtUtc;
        var minutes = Math.Max(0, (endRef - entity.SessionStartUtc).TotalMinutes);
        var dto = new DeviceSessionRecordDto(
            entity.Id, entity.DeviceId, entity.BootTimeUtc, entity.SessionStartUtc,
            entity.SessionEndUtc, Math.Round(minutes, 1), entity.EndReason);

        return Ok(ApiResponse<DeviceSessionRecordDto>.Ok(dto));
    }

    [HttpPost("activity/apps")]
    public async Task<ActionResult<ApiResponse<int>>> ReportAppUsageBatch(
        [FromBody] ReportAppUsageBatchRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!CanWriteForDevice(request.DeviceId))
        {
            return Forbid();
        }

        if (request.ActiveApps is null || request.ActiveApps.Count == 0)
        {
            return Ok(ApiResponse<int>.Ok(0));
        }

        var now = DateTimeOffset.UtcNow;
        var localDate = string.IsNullOrWhiteSpace(request.LocalDate) ? now.ToLocalTime().ToString("yyyy-MM-dd") : request.LocalDate.Trim();
        var intervalSec = Math.Clamp(request.SampleIntervalSeconds, 5, 300);

        var existing = await dbContext.AppUsages
            .Where(a => a.DeviceId == request.DeviceId && a.LocalDate == localDate)
            .ToDictionaryAsync(a => a.ProcessName, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var updated = 0;
        foreach (var app in request.ActiveApps)
        {
            if (string.IsNullOrWhiteSpace(app.ProcessName)) continue;
            var proc = app.ProcessName.Trim();
            var display = string.IsNullOrWhiteSpace(app.ApplicationName) ? proc : app.ApplicationName.Trim();

            if (existing.TryGetValue(proc, out var row))
            {
                row.ApplicationName = display;
                row.LastActiveAtUtc = now;
                row.TotalSeconds += intervalSec;
                if (app.IsNewLaunch) row.LaunchCount++;
            }
            else
            {
                var created = new AppUsageRecord
                {
                    DeviceId = request.DeviceId,
                    LocalDate = localDate,
                    ProcessName = proc,
                    ApplicationName = display,
                    FirstOpenedAtUtc = now,
                    LastActiveAtUtc = now,
                    TotalSeconds = intervalSec,
                    LaunchCount = 1
                };
                dbContext.AppUsages.Add(created);
                existing[proc] = created;
            }
            updated++;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok(ApiResponse<int>.Ok(updated));
    }

    [HttpPost("activity/downloads")]
    public async Task<ActionResult<ApiResponse<DownloadActivityRecordDto>>> ReportDownload(
        [FromBody] ReportDownloadRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!CanWriteForDevice(request.DeviceId))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return BadRequest(ApiResponse<DownloadActivityRecordDto>.Fail("Tên tệp tải xuống không hợp lệ.", "INVALID_FILENAME"));
        }

        var entity = new DownloadActivityRecord
        {
            DeviceId = request.DeviceId,
            FileName = Path.GetFileName(request.FileName.Trim()),
            FileExtension = (request.FileExtension ?? string.Empty).Trim(),
            FileSizeBytes = Math.Max(0, request.FileSizeBytes),
            DetectedAtUtc = request.DetectedAtUtc == default ? DateTimeOffset.UtcNow : request.DetectedAtUtc
        };

        dbContext.DownloadActivities.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = new DownloadActivityRecordDto(
            entity.Id, entity.DeviceId, entity.FileName, entity.FileExtension, entity.FileSizeBytes, entity.DetectedAtUtc);

        await hubContext.Clients.All.SendAsync("DownloadDetected", dto, cancellationToken);
        return Ok(ApiResponse<DownloadActivityRecordDto>.Ok(dto));
    }

    [HttpGet("activity/report")]
    public async Task<ActionResult<ApiResponse<ActivityReportSummaryDto>>> GetActivityReport(
        [FromQuery] Guid? deviceId,
        [FromQuery] int days = 7,
        CancellationToken cancellationToken = default)
    {
        Guid targetId;
        if (User.IsInRole(nameof(DeviceRole.Admin)))
        {
            if (deviceId.HasValue)
            {
                targetId = deviceId.Value;
            }
            else
            {
                var client = await dbContext.PairedDevices.AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Role == DeviceRole.Client && d.IsPaired, cancellationToken);
                targetId = client?.Id ?? Guid.Empty;
            }
        }
        else
        {
            var callerText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
            if (!Guid.TryParse(callerText, out targetId))
            {
                return Forbid();
            }
        }

        var safeDays = Math.Clamp(days, 1, 90);
        var fromUtc = DateTimeOffset.UtcNow.AddDays(-safeDays);
        var todayLocal = DateTimeOffset.Now.ToString("yyyy-MM-dd");
        var startOfTodayUtc = new DateTimeOffset(DateTimeOffset.Now.Date, DateTimeOffset.Now.Offset).ToUniversalTime();

        var sessionEntities = await dbContext.DeviceSessions.AsNoTracking()
            .Where(s => s.DeviceId == targetId && s.SessionStartUtc >= fromUtc)
            .OrderByDescending(s => s.SessionStartUtc)
            .Take(100)
            .ToListAsync(cancellationToken);

        var sessions = sessionEntities.Select(s =>
        {
            var endRef = s.SessionEndUtc ?? s.LastUpdatedAtUtc;
            var mins = Math.Max(0, (endRef - s.SessionStartUtc).TotalMinutes);
            return new DeviceSessionRecordDto(
                s.Id, s.DeviceId, s.BootTimeUtc, s.SessionStartUtc, s.SessionEndUtc, Math.Round(mins, 1), s.EndReason);
        }).ToList();

        var totalMinsRange = sessions.Sum(s => s.DurationMinutes);
        var totalMinsToday = sessions
            .Where(s => s.SessionStartUtc >= startOfTodayUtc || (s.SessionEndUtc ?? DateTimeOffset.UtcNow) >= startOfTodayUtc)
            .Sum(s => s.DurationMinutes);

        var appEntities = await dbContext.AppUsages.AsNoTracking()
            .Where(a => a.DeviceId == targetId && a.LastActiveAtUtc >= fromUtc)
            .OrderByDescending(a => a.LocalDate)
            .ThenByDescending(a => a.TotalSeconds)
            .Take(200)
            .ToListAsync(cancellationToken);

        var appUsages = appEntities.Select(a => new AppUsageRecordDto(
            a.Id, a.DeviceId, a.LocalDate, a.ProcessName, a.ApplicationName,
            a.FirstOpenedAtUtc, a.LastActiveAtUtc, Math.Round(a.TotalSeconds / 60.0, 1), a.LaunchCount)).ToList();

        var downloads = await dbContext.DownloadActivities.AsNoTracking()
            .Where(d => d.DeviceId == targetId && d.DetectedAtUtc >= fromUtc)
            .OrderByDescending(d => d.DetectedAtUtc)
            .Take(200)
            .Select(d => new DownloadActivityRecordDto(
                d.Id, d.DeviceId, d.FileName, d.FileExtension, d.FileSizeBytes, d.DetectedAtUtc))
            .ToListAsync(cancellationToken);

        var summary = new ActivityReportSummaryDto(
            targetId,
            Math.Round(totalMinsToday, 1),
            Math.Round(totalMinsToday / 60.0, 2),
            Math.Round(totalMinsRange, 1),
            Math.Round(totalMinsRange / 60.0, 2),
            sessions,
            appUsages,
            downloads,
            DateTimeOffset.UtcNow);

        return Ok(ApiResponse<ActivityReportSummaryDto>.Ok(summary));
    }

    /// <summary>
    /// Xuất toàn bộ lịch sử mở/tắt máy, duyệt web, cảnh báo đỏ đen, ứng dụng đã mở, tải xuống &amp; nhật ký thành 1 chuỗi văn bản .txt.
    /// </summary>
    [HttpGet("reports/export-txt")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<string>>> ExportConsolidatedTxt(
        [FromQuery] Guid? deviceId,
        [FromQuery] int days = 30,
        CancellationToken cancellationToken = default)
    {
        var summaryRes = await GetActivityReport(deviceId, days, cancellationToken);
        if (summaryRes.Result is not OkObjectResult okSummary ||
            okSummary.Value is not ApiResponse<ActivityReportSummaryDto> summaryApi ||
            !summaryApi.Success || summaryApi.Data is null)
        {
            return BadRequest(ApiResponse<string>.Fail("Không tổng hợp được dữ liệu báo cáo hoạt động.", "REPORT_FAILED"));
        }

        var activity = summaryApi.Data;
        var targetId = activity.DeviceId;
        var clampedDays = Math.Clamp(days, 1, 90);
        var sinceUtc = DateTimeOffset.UtcNow.AddDays(-clampedDays);

        var deviceName = await dbContext.PairedDevices.AsNoTracking()
            .Where(d => d.Id == targetId)
            .Select(d => d.DeviceName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Client";

        var webRecords = await dbContext.WebVisitRecords.AsNoTracking()
            .Where(v => v.DeviceId == targetId && v.VisitedAtUtc >= sinceUtc)
            .OrderByDescending(v => v.VisitedAtUtc)
            .Take(300)
            .Select(v => new WebVisitRecordDto(
                v.Id, v.DeviceId, v.BrowserName, v.Domain, v.SafeUrl, v.PageTitle,
                v.VisitCount, v.VisitedAtUtc, v.IsFlaggedGambling, v.FlagReason, v.Source))
            .ToListAsync(cancellationToken);

        var alerts = webRecords.Where(v => v.IsFlaggedGambling).ToList();
        var uniqueDomains = webRecords.Select(v => v.Domain).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var webSummary = new WebSafetySummaryDto(targetId, clampedDays, webRecords.Count, alerts.Count, uniqueDomains, alerts, webRecords);

        var auditLogs = await dbContext.AuditLogs.AsNoTracking()
            .Where(l => l.TimestampUtc >= sinceUtc)
            .OrderByDescending(l => l.TimestampUtc)
            .Take(60)
            .Select(l => new AuditLogDto(
                l.Id, l.EventType, l.Status, l.ActorName, l.DeviceId, l.Summary, l.Details, l.SourceIp, l.TimestampUtc))
            .ToListAsync(cancellationToken);

        var text = ConsolidatedReportFormatter.BuildTextReport(deviceName, clampedDays, activity, webSummary, auditLogs);
        return Ok(ApiResponse<string>.Ok(text, "Đã tổng hợp báo cáo văn bản .txt."));
    }

    /// <summary>
    /// Admin đặt hoặc đổi mật khẩu bảo vệ chống tắt ứng dụng Client (chỉ lưu bản băm salted SHA-256).
    /// </summary>
    [HttpPost("admin/exit-password")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<AdminExitPasswordPolicyDto>>> SetExitPassword(
        [FromBody] SetAdminExitPasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Trim().Length < 6)
        {
            return BadRequest(ApiResponse<AdminExitPasswordPolicyDto>.Fail(
                "Mật khẩu bảo vệ thoát app phải dài tối thiểu 6 ký tự.", "WEAK_PASSWORD"));
        }

        var admin = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var now = DateTimeOffset.UtcNow;
        var policy = new AdminExitPasswordPolicyDto(
            IsPasswordConfigured: true,
            PasswordHash: CryptoHelper.HashSecret(request.NewPassword.Trim()),
            UpdatedAtUtc: now,
            UpdatedByAdmin: admin);

        var json = JsonSerializer.Serialize(policy);
        var existing = await dbContext.AppSettings.FirstOrDefaultAsync(s => s.Key == ExitPasswordSettingKey, cancellationToken);
        if (existing is null)
        {
            dbContext.AppSettings.Add(new AppSetting
            {
                Key = ExitPasswordSettingKey,
                Value = json,
                Description = "Bản băm mật khẩu Admin bảo vệ thoát app Client",
                UpdatedAtUtc = now
            });
        }
        else
        {
            existing.Value = json;
            existing.UpdatedAtUtc = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.SettingsUpdated,
            AuditStatus.Success,
            admin,
            "Admin đã thiết lập/cập nhật mật khẩu bảo vệ chống thoát ứng dụng Client.",
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        await hubContext.Clients.All.SendAsync("ExitPasswordUpdated", policy, cancellationToken);
        return Ok(ApiResponse<AdminExitPasswordPolicyDto>.Ok(policy, "Đã cập nhật mật khẩu bảo vệ thoát app Client."));
    }

    /// <summary>
    /// Cho phép thiết bị đã xác thực HOẶC ứng dụng Client cục bộ (127.0.0.1) đọc chính sách mật khẩu
    /// (CHỈ trả về bản băm salted SHA-256, không lộ mật khẩu gốc) để luôn chặn thoát app kể cả khi chưa đồng bộ SignalR.
    /// </summary>
    [HttpGet("admin/exit-password/policy")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<AdminExitPasswordPolicyDto>>> GetExitPasswordPolicy(
        CancellationToken cancellationToken)
    {
        if (!IsAuthenticatedOrLoopback())
        {
            return Unauthorized(ApiResponse<AdminExitPasswordPolicyDto>.Fail("Yêu cầu xác thực thiết bị.", "UNAUTHORIZED"));
        }

        var policy = await LoadExitPasswordPolicyAsync(cancellationToken);
        return Ok(ApiResponse<AdminExitPasswordPolicyDto>.Ok(policy));
    }

    [HttpPost("admin/exit-password/verify")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<VerifyExitPasswordResponseDto>>> VerifyExitPassword(
        [FromBody] VerifyExitPasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!IsAuthenticatedOrLoopback())
        {
            return Unauthorized(ApiResponse<VerifyExitPasswordResponseDto>.Fail("Yêu cầu xác thực thiết bị.", "UNAUTHORIZED"));
        }

        var policy = await LoadExitPasswordPolicyAsync(cancellationToken);
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";
        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        Guid.TryParse(callerIdText, out var callerId);

        if (!policy.IsPasswordConfigured || string.IsNullOrWhiteSpace(policy.PasswordHash))
        {
            return Ok(ApiResponse<VerifyExitPasswordResponseDto>.Ok(
                new VerifyExitPasswordResponseDto(true, "Admin chưa đặt mật khẩu khóa thoát app.")));
        }

        var ok = CryptoHelper.VerifySecret(request.Password?.Trim() ?? string.Empty, policy.PasswordHash);

        await auditLogger.LogAsync(
            ok ? AuditEventType.AdminLogin : AuditEventType.AuthorizationDenied,
            ok ? AuditStatus.Success : AuditStatus.Denied,
            actor,
            ok
                ? $"Xác thực mật khẩu Admin thành công cho thao tác '{request.ActionContext}'."
                : $"Nhập sai mật khẩu Admin khi thử '{request.ActionContext}'.",
            deviceId: callerId == Guid.Empty ? null : callerId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<VerifyExitPasswordResponseDto>.Ok(
            new VerifyExitPasswordResponseDto(ok, ok ? "Mật khẩu Admin hợp lệ." : "Mật khẩu Admin không đúng.")));
    }

    private async Task<AdminExitPasswordPolicyDto> LoadExitPasswordPolicyAsync(CancellationToken cancellationToken)
    {
        var setting = await dbContext.AppSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == ExitPasswordSettingKey, cancellationToken);
        if (setting is null)
        {
            return new AdminExitPasswordPolicyDto(false, null, null, null);
        }

        try
        {
            return JsonSerializer.Deserialize<AdminExitPasswordPolicyDto>(setting.Value)
                ?? new AdminExitPasswordPolicyDto(false, null, null, null);
        }
        catch
        {
            return new AdminExitPasswordPolicyDto(false, null, null, null);
        }
    }

    private bool IsAuthenticatedOrLoopback()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var remoteIp = HttpContext.Connection.RemoteIpAddress;
        if (remoteIp is null)
        {
            return false;
        }

        var normalized = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp;
        return IPAddress.IsLoopback(normalized);
    }

    private bool CanWriteForDevice(Guid targetDeviceId)
    {
        if (User.IsInRole(nameof(DeviceRole.Admin))) return true;
        var text = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        return Guid.TryParse(text, out var id) && id == targetDeviceId;
    }
}
