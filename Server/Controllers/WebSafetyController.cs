using System.Text.Json;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Policies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quản lý chính sách An toàn Web gia đình, lịch sử tên miền minh bạch và cảnh báo web đỏ đen / cờ bạc.
/// - Tuyệt đối không thu thập mật khẩu, cookie hay tham số URL nhạy cảm (chỉ lưu tên miền, URL đã cắt query string và tiêu đề).
/// - Chỉ Admin được thay đổi chính sách và xem báo cáo tổng hợp; Client chỉ được đọc chính sách của mình và gửi báo cáo.
/// </summary>
[ApiController]
[Route("api/web-safety")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class WebSafetyController(
    FamilyManagerDbContext dbContext,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpGet("policy/{deviceId:guid}")]
    public async Task<ActionResult<ApiResponse<WebSafetyPolicyDto>>> GetPolicy(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        if (!IsAdminOrOwningClient(deviceId))
        {
            return Forbid();
        }

        var policy = await GetOrDefaultPolicyEntityAsync(deviceId, cancellationToken);
        return Ok(ApiResponse<WebSafetyPolicyDto>.Ok(MapPolicy(policy), "Đã lấy chính sách An toàn Web."));
    }

    [HttpPost("policy/{deviceId:guid}")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<WebSafetyPolicyDto>>> UpdatePolicy(
        Guid deviceId,
        [FromBody] UpdateWebSafetyPolicyRequestDto request,
        CancellationToken cancellationToken)
    {
        var domains = (request.CustomBlockedDomains ?? [])
            .Select(WebSafetyClassifier.ExtractDomain)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();

        var keywords = (request.CustomKeywords ?? [])
            .Select(k => k.Trim().ToLowerInvariant())
            .Where(k => k.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();

        var entity = await dbContext.WebSafetyPolicies.FirstOrDefaultAsync(p => p.DeviceId == deviceId, cancellationToken);
        if (entity is null)
        {
            entity = new WebSafetyPolicy { DeviceId = deviceId };
            dbContext.WebSafetyPolicies.Add(entity);
        }

        entity.MonitoringEnabled = request.MonitoringEnabled;
        entity.GamblingDetectionEnabled = request.GamblingDetectionEnabled;
        entity.DnsCacheCheckEnabled = request.DnsCacheCheckEnabled;
        entity.BlockWithHostsEnabled = request.BlockWithHostsEnabled;
        entity.CustomBlockedDomainsJson = JsonSerializer.Serialize(domains);
        entity.CustomKeywordsJson = JsonSerializer.Serialize(keywords);
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = MapPolicy(entity);
        await hubContext.Clients.All.SendAsync("WebSafetyPolicyUpdated", dto, cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        await auditLogger.LogAsync(
            AuditEventType.PolicyUpdated,
            AuditStatus.Success,
            actor,
            $"Cập nhật chính sách An toàn Web (Monitoring={dto.MonitoringEnabled}, Đỏ đen={dto.GamblingDetectionEnabled}, DNS={dto.DnsCacheCheckEnabled}, Chặn={domains.Count} miền).",
            deviceId: deviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<WebSafetyPolicyDto>.Ok(dto, "Đã lưu và đẩy chính sách An toàn Web xuống Client."));
    }

    [HttpPost("visits")]
    public async Task<ActionResult<ApiResponse<int>>> ReportVisits(
        [FromBody] ReportWebVisitsBatchRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!IsAdminOrOwningClient(request.DeviceId))
        {
            return Forbid();
        }

        if (request.Visits is null || request.Visits.Count == 0)
        {
            return Ok(ApiResponse<int>.Ok(0, "Không có lượt truy cập mới."));
        }

        var policy = await GetOrDefaultPolicyEntityAsync(request.DeviceId, cancellationToken);
        if (!policy.MonitoringEnabled)
        {
            return Ok(ApiResponse<int>.Ok(0, "Theo dõi An toàn Web đang tắt."));
        }

        var customDomains = DeserializeList(policy.CustomBlockedDomainsJson);
        var customKeywords = DeserializeList(policy.CustomKeywordsJson);

        var inserted = 0;
        var alerts = new List<WebSafetyAlertEventDto>();

        // Tải sẵn các bản ghi gần nhất để chống trùng lặp hiệu quả
        var windowCutoff = DateTimeOffset.UtcNow.AddDays(-7);
        var recentExisting = await dbContext.WebVisitRecords
            .Where(v => v.DeviceId == request.DeviceId && v.VisitedAtUtc >= windowCutoff)
            .ToListAsync(cancellationToken);

        foreach (var item in request.Visits.Take(120))
        {
            var domain = WebSafetyClassifier.ExtractDomain(string.IsNullOrWhiteSpace(item.Domain) ? item.SafeUrl : item.Domain);
            if (string.IsNullOrWhiteSpace(domain))
            {
                continue;
            }

            var safeUrl = WebSafetyClassifier.SanitizeUrlForPrivacy(string.IsNullOrWhiteSpace(item.SafeUrl) ? domain : item.SafeUrl);
            var browser = string.IsNullOrWhiteSpace(item.BrowserName) ? "Unknown" : item.BrowserName.Trim();
            if (browser.Length > 64) browser = browser[..64];

            var title = (item.PageTitle ?? string.Empty).Trim();
            if (title.Length > 280) title = title[..280];

            var source = string.Equals(item.Source, "DnsCache", StringComparison.OrdinalIgnoreCase)
                ? "DnsCache"
                : "BrowserHistory";

            var eval = WebSafetyClassifier.Evaluate(
                domain,
                title,
                policy.GamblingDetectionEnabled,
                customDomains,
                customKeywords);

            // Nếu là nguồn DNS Cache, CHỈ lưu các tên miền bị gắn cờ cảnh báo để tránh rác hệ thống!
            if (source == "DnsCache" && !eval.IsFlagged)
            {
                continue;
            }

            var visitedUtc = item.VisitedAtUtc == default ? DateTimeOffset.UtcNow : item.VisitedAtUtc.ToUniversalTime();

            // Chống trùng lặp: cùng Browser + SafeUrl/Domain + Source trong vòng 2 phút (hoặc cùng mốc giờ trình duyệt)
            var existing = recentExisting.FirstOrDefault(e =>
                e.BrowserName.Equals(browser, StringComparison.OrdinalIgnoreCase) &&
                e.Source.Equals(source, StringComparison.OrdinalIgnoreCase) &&
                e.SafeUrl.Equals(safeUrl, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((e.VisitedAtUtc - visitedUtc).TotalSeconds) < 120);

            if (existing is not null)
            {
                if (item.VisitCount > existing.VisitCount)
                {
                    existing.VisitCount = item.VisitCount;
                }
                if (eval.IsFlagged && !existing.IsFlaggedGambling)
                {
                    existing.IsFlaggedGambling = true;
                    existing.FlagReason = eval.Reason;
                }
                continue;
            }

            var record = new WebVisitRecord
            {
                DeviceId = request.DeviceId,
                BrowserName = browser,
                Domain = domain,
                SafeUrl = safeUrl,
                PageTitle = title,
                VisitCount = Math.Max(1, item.VisitCount),
                VisitedAtUtc = visitedUtc,
                IsFlaggedGambling = eval.IsFlagged,
                FlagReason = eval.Reason,
                Source = source
            };

            dbContext.WebVisitRecords.Add(record);
            recentExisting.Add(record);
            inserted++;

            if (eval.IsFlagged)
            {
                alerts.Add(new WebSafetyAlertEventDto(
                    request.DeviceId,
                    domain,
                    browser,
                    source,
                    eval.Reason ?? "Cảnh báo trang bị hạn chế / đỏ đen",
                    visitedUtc));
            }
        }

        if (inserted > 0 || dbContext.ChangeTracker.HasChanges())
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        foreach (var alert in alerts.Take(10))
        {
            await hubContext.Clients.All.SendAsync("WebSafetyAlert", alert, cancellationToken);
            await auditLogger.LogAsync(
                AuditEventType.PolicyApplied,
                AuditStatus.Denied,
                "WebSafetyMonitor",
                $"Cảnh báo truy cập nghi ngờ đỏ đen/hạn chế: {alert.Domain} ({alert.BrowserName} • {alert.Source}) — {alert.FlagReason}",
                deviceId: request.DeviceId,
                sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken: cancellationToken);
        }

        return Ok(ApiResponse<int>.Ok(inserted, $"Đã ghi nhận {inserted} lượt truy cập web ({alerts.Count} cảnh báo)."));
    }

    [HttpGet("summary/{deviceId:guid}")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<WebSafetySummaryDto>>> GetSummary(
        Guid deviceId,
        [FromQuery] int days = 7,
        [FromQuery] bool onlyFlagged = false,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        days = Math.Clamp(days, 1, 90);
        var sinceUtc = DateTimeOffset.UtcNow.AddDays(-days);

        var query = dbContext.WebVisitRecords
            .AsNoTracking()
            .Where(v => v.DeviceId == deviceId && v.VisitedAtUtc >= sinceUtc);

        var allWindow = await query
            .OrderByDescending(v => v.VisitedAtUtc)
            .Take(500)
            .ToListAsync(cancellationToken);

        var trimmedSearch = (search ?? string.Empty).Trim();
        IEnumerable<WebVisitRecord> filtered = allWindow;
        if (!string.IsNullOrEmpty(trimmedSearch))
        {
            filtered = filtered.Where(v =>
                v.Domain.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase) ||
                v.PageTitle.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase) ||
                v.BrowserName.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase) ||
                (v.FlagReason?.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase) == true));
        }

        if (onlyFlagged)
        {
            filtered = filtered.Where(v => v.IsFlaggedGambling);
        }

        var filteredList = filtered.ToList();
        var alerts = allWindow
            .Where(v => v.IsFlaggedGambling)
            .Take(150)
            .Select(MapVisit)
            .ToList();

        var uniqueDomains = allWindow
            .Select(v => v.Domain)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var summary = new WebSafetySummaryDto(
            deviceId,
            days,
            allWindow.Count,
            alerts.Count,
            uniqueDomains,
            alerts,
            filteredList.Take(250).Select(MapVisit).ToList());

        return Ok(ApiResponse<WebSafetySummaryDto>.Ok(summary, "Đã tổng hợp báo cáo An toàn Web."));
    }

    private async Task<WebSafetyPolicy> GetOrDefaultPolicyEntityAsync(Guid deviceId, CancellationToken ct)
    {
        var existing = await dbContext.WebSafetyPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.DeviceId == deviceId, ct);

        return existing ?? new WebSafetyPolicy
        {
            DeviceId = deviceId,
            MonitoringEnabled = true,
            GamblingDetectionEnabled = true,
            DnsCacheCheckEnabled = true,
            BlockWithHostsEnabled = false,
            CustomBlockedDomainsJson = "[]",
            CustomKeywordsJson = "[]",
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private bool IsAdminOrOwningClient(Guid deviceId)
    {
        if (User.IsInRole(nameof(DeviceRole.Admin))) return true;
        var callerText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        return Guid.TryParse(callerText, out var callerId) && callerId == deviceId;
    }

    private static List<string> DeserializeList(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static WebSafetyPolicyDto MapPolicy(WebSafetyPolicy p) =>
        new(
            p.DeviceId,
            p.MonitoringEnabled,
            p.GamblingDetectionEnabled,
            p.DnsCacheCheckEnabled,
            p.BlockWithHostsEnabled,
            DeserializeList(p.CustomBlockedDomainsJson),
            DeserializeList(p.CustomKeywordsJson),
            p.UpdatedAtUtc);

    private static WebVisitRecordDto MapVisit(WebVisitRecord v) =>
        new(
            v.Id,
            v.DeviceId,
            v.BrowserName,
            v.Domain,
            v.SafeUrl,
            v.PageTitle,
            v.VisitCount,
            v.VisitedAtUtc,
            v.IsFlaggedGambling,
            v.FlagReason,
            v.Source);
}
