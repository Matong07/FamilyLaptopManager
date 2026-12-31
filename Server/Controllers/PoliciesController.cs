using System.Text.Json;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quản lý chính sách thời gian sử dụng (Screen Time) và ứng dụng trên Client (mục 3.2 &amp; 3.3).
/// Mọi thao tác đều yêu cầu quyền Admin, hỗ trợ khôi phục/tạm dừng, và chặn hạn chế ứng dụng hệ thống.
/// </summary>
[ApiController]
[Route("api/policies")]
[Authorize(Policy = AuthConstants.PolicyAdminOnly)]
public sealed class PoliciesController(
    FamilyManagerDbContext dbContext,
    InstalledApplicationScanner appScanner,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpPut("screen-time/{deviceId:guid}")]
    [HttpPost("screen-time/{deviceId:guid}")]
    public async Task<ActionResult<ApiResponse<ScreenTimePolicyDto>>> UpsertScreenTimePolicy(
        Guid deviceId,
        [FromBody] UpdateScreenTimePolicyRequestDto request,
        CancellationToken cancellationToken)
    {
        var deviceExists = await dbContext.PairedDevices.AnyAsync(d => d.Id == deviceId, cancellationToken);
        if (!deviceExists)
        {
            return NotFound(ApiResponse<ScreenTimePolicyDto>.Fail("Không tìm thấy thiết bị.", "DEVICE_NOT_FOUND"));
        }

        if (request.DailyLimitMinutes is < 15 or > 1440)
        {
            return BadRequest(ApiResponse<ScreenTimePolicyDto>.Fail(
                "Giới hạn sử dụng mỗi ngày phải nằm trong khoảng 15–1440 phút.", "INVALID_LIMIT"));
        }

        var safeWarning = Math.Clamp(request.WarningBeforeMinutes, 1, Math.Max(1, request.DailyLimitMinutes - 1));
        var rulesJson = JsonSerializer.Serialize(request.Rules ?? []);

        var policy = await dbContext.ScreenTimePolicies.FirstOrDefaultAsync(p => p.DeviceId == deviceId, cancellationToken);
        if (policy is null)
        {
            policy = new ScreenTimePolicy
            {
                DeviceId = deviceId,
                IsEnabled = request.IsEnabled,
                DailyLimitMinutes = request.DailyLimitMinutes,
                WarningBeforeMinutes = safeWarning,
                ScheduleRulesJson = rulesJson,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            dbContext.ScreenTimePolicies.Add(policy);
        }
        else
        {
            policy.IsEnabled = request.IsEnabled;
            policy.DailyLimitMinutes = request.DailyLimitMinutes;
            policy.WarningBeforeMinutes = safeWarning;
            policy.ScheduleRulesJson = rulesJson;
            policy.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.PolicyUpdated,
            AuditStatus.Success,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Cập nhật chính sách Screen Time: {(policy.IsEnabled ? "Bật" : "Tắt")}, {policy.DailyLimitMinutes} phút/ngày, cảnh báo trước {policy.WarningBeforeMinutes} phút.",
            deviceId: deviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dto = MapScreenTime(policy, request.Rules ?? []);
        await hubContext.Clients.All.SendAsync("PolicyUpdated", new PolicyUpdatedEventDto(PolicyType.ScreenTime, deviceId, DateTimeOffset.UtcNow), cancellationToken);

        return Ok(ApiResponse<ScreenTimePolicyDto>.Ok(dto, "Đã lưu và gửi chính sách thời gian sử dụng tới Client (không cần Client phê duyệt lại)."));
    }

    [HttpPost("screen-time/{deviceId:guid}/pause")]
    public async Task<ActionResult<ApiResponse<ScreenTimePolicyDto>>> PauseScreenTimePolicy(
        Guid deviceId,
        [FromBody] PausePolicyRequestDto request,
        CancellationToken cancellationToken)
    {
        var policy = await dbContext.ScreenTimePolicies.FirstOrDefaultAsync(p => p.DeviceId == deviceId, cancellationToken);
        if (policy is null)
        {
            return NotFound(ApiResponse<ScreenTimePolicyDto>.Fail("Thiết bị chưa có chính sách Screen Time.", "POLICY_NOT_FOUND"));
        }

        policy.IsPaused = request.IsPaused;
        policy.PausedUntilUtc = request.IsPaused && request.DurationMinutes is > 0
            ? DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(request.DurationMinutes.Value, 5, 1440))
            : null;
        policy.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.PolicyUpdated,
            AuditStatus.Success,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            request.IsPaused ? "Đã tạm dừng chính sách Screen Time." : "Đã khôi phục (bật lại) chính sách Screen Time.",
            deviceId: deviceId,
            details: request.Reason,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dto = MapScreenTime(policy, DeserializeRules(policy.ScheduleRulesJson));
        await hubContext.Clients.All.SendAsync("PolicyUpdated", new PolicyUpdatedEventDto(PolicyType.ScreenTime, deviceId, DateTimeOffset.UtcNow), cancellationToken);

        return Ok(ApiResponse<ScreenTimePolicyDto>.Ok(dto,
            request.IsPaused ? "Đã tạm dừng chính sách." : "Đã khôi phục chính sách."));
    }

    [HttpPost("screen-time/{deviceId:guid}/extend")]
    public async Task<ActionResult<ApiResponse<ScreenTimePolicyDto>>> ExtendScreenTime(
        Guid deviceId,
        [FromBody] ExtendScreenTimeRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request.ExtraMinutes is < 5 or > 480)
        {
            return BadRequest(ApiResponse<ScreenTimePolicyDto>.Fail(
                "Số phút gia hạn phải nằm trong khoảng 5–480 phút.", "INVALID_EXTENSION"));
        }

        var policy = await dbContext.ScreenTimePolicies.FirstOrDefaultAsync(p => p.DeviceId == deviceId, cancellationToken);
        if (policy is null)
        {
            return NotFound(ApiResponse<ScreenTimePolicyDto>.Fail("Thiết bị chưa có chính sách Screen Time.", "POLICY_NOT_FOUND"));
        }

        policy.DailyLimitMinutes = Math.Min(1440, policy.DailyLimitMinutes + request.ExtraMinutes);
        policy.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.PolicyUpdated,
            AuditStatus.Success,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Đã gia hạn thêm {request.ExtraMinutes} phút (tổng giới hạn mới: {policy.DailyLimitMinutes} phút/ngày).",
            deviceId: deviceId,
            details: request.Reason,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dto = MapScreenTime(policy, DeserializeRules(policy.ScheduleRulesJson));
        await hubContext.Clients.All.SendAsync("PolicyUpdated", new PolicyUpdatedEventDto(PolicyType.ScreenTime, deviceId, DateTimeOffset.UtcNow), cancellationToken);

        return Ok(ApiResponse<ScreenTimePolicyDto>.Ok(dto,
            $"Đã gia hạn thêm {request.ExtraMinutes} phút."));
    }

    [HttpPost("apps/{deviceId:guid}/scan")]
    public async Task<ActionResult<ApiResponse<AppScanResultDto>>> ScanInstalledApps(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        var deviceExists = await dbContext.PairedDevices.AnyAsync(d => d.Id == deviceId, cancellationToken);
        if (!deviceExists)
        {
            return NotFound(ApiResponse<AppScanResultDto>.Fail("Không tìm thấy thiết bị.", "DEVICE_NOT_FOUND"));
        }

        var installed = appScanner.ScanInstalledApplications();
        var existing = await dbContext.AppPolicies
            .Where(a => a.DeviceId == deviceId)
            .ToListAsync(cancellationToken);

        var existingNames = existing.Select(e => e.ApplicationName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasPreviousBaseline = existing.Count > 0;
        var newlyDetected = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var app in installed)
        {
            if (existingNames.Contains(app.ApplicationName))
            {
                continue;
            }

            var isNew = hasPreviousBaseline;
            if (isNew)
            {
                newlyDetected++;
            }

            var rule = new AppPolicyRule
            {
                DeviceId = deviceId,
                ApplicationName = app.ApplicationName,
                Publisher = app.Publisher,
                InstallLocation = app.InstallLocation,
                Category = AppCategory.Uncategorized,
                IsRestricted = false,
                IsNewApplication = isNew,
                UpdatedAtUtc = now
            };
            dbContext.AppPolicies.Add(rule);
            existing.Add(rule);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.PolicyApplied,
            AuditStatus.Success,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Đã quét {installed.Count} ứng dụng đã cài đặt ({newlyDetected} ứng dụng mới phát hiện).",
            deviceId: deviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dtos = existing
            .OrderByDescending(a => a.IsNewApplication)
            .ThenBy(a => a.ApplicationName, StringComparer.OrdinalIgnoreCase)
            .Select(MapApp)
            .ToList();

        return Ok(ApiResponse<AppScanResultDto>.Ok(
            new AppScanResultDto(installed.Count, newlyDetected, dtos, now)));
    }

    [HttpPut("apps/{deviceId:guid}/{ruleId:guid}")]
    [HttpPost("apps/{deviceId:guid}/{ruleId:guid}")]
    public async Task<ActionResult<ApiResponse<AppPolicyDto>>> UpdateAppPolicy(
        Guid deviceId,
        Guid ruleId,
        [FromBody] UpdateAppPolicyRequestDto request,
        CancellationToken cancellationToken)
    {
        var rule = await dbContext.AppPolicies
            .FirstOrDefaultAsync(a => a.DeviceId == deviceId && a.Id == ruleId, cancellationToken);
        if (rule is null)
        {
            return NotFound(ApiResponse<AppPolicyDto>.Fail("Không tìm thấy quy tắc ứng dụng.", "APP_RULE_NOT_FOUND"));
        }

        // Bảo vệ an toàn: không cho phép hạn chế ứng dụng hệ thống.
        if (request.Category == AppCategory.System && request.IsRestricted)
        {
            return BadRequest(ApiResponse<AppPolicyDto>.Fail(
                "Không được phép hạn chế ứng dụng thuộc nhóm Hệ thống (System).", "SYSTEM_APP_PROTECTED"));
        }

        rule.Category = request.Category;
        rule.IsRestricted = request.IsRestricted;
        if (request.ClearNewFlag)
        {
            rule.IsNewApplication = false;
        }
        rule.UpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.PolicyUpdated,
            AuditStatus.Success,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Cập nhật ứng dụng '{rule.ApplicationName}': phân loại {rule.Category}, hạn chế={rule.IsRestricted}.",
            deviceId: deviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dto = MapApp(rule);
        await hubContext.Clients.All.SendAsync("PolicyUpdated", new PolicyUpdatedEventDto(PolicyType.ApplicationControl, deviceId, DateTimeOffset.UtcNow), cancellationToken);

        return Ok(ApiResponse<AppPolicyDto>.Ok(dto, "Đã cập nhật và gửi chính sách ứng dụng tới Client."));
    }

    private static IReadOnlyList<DailyScheduleRuleDto> DeserializeRules(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<DailyScheduleRuleDto>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static ScreenTimePolicyDto MapScreenTime(ScreenTimePolicy p, IReadOnlyList<DailyScheduleRuleDto> rules) =>
        new(p.Id, p.DeviceId, p.IsEnabled, p.DailyLimitMinutes, p.WarningBeforeMinutes,
            p.IsPaused, p.PausedUntilUtc, rules, p.UpdatedAtUtc);

    private static AppPolicyDto MapApp(AppPolicyRule a) =>
        new(a.Id, a.DeviceId, a.ApplicationName, a.Publisher, a.InstallLocation,
            a.Category, a.IsRestricted, a.IsNewApplication, a.UpdatedAtUtc);
}
