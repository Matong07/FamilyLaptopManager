using System.Text.Json;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// API phục vụ giao diện Client minh bạch (chính sách đang áp dụng, thông báo, yêu cầu hỗ trợ).
/// Kiểm tra quyền chặt chẽ: Client chỉ đọc/ghi dữ liệu của chính mình; Admin xem toàn bộ.
/// </summary>
[ApiController]
[Route("api")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class ClientPortalController(
    FamilyManagerDbContext dbContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpGet("devices/{deviceId:guid}/profile")]
    public async Task<ActionResult<ApiResponse<DeviceInfoDto>>> GetDeviceProfile(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        if (!CanAccessDevice(deviceId))
        {
            return Forbid();
        }

        var device = await dbContext.PairedDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);

        if (device is null)
        {
            return NotFound(ApiResponse<DeviceInfoDto>.Fail("Không tìm thấy hồ sơ thiết bị.", "DEVICE_NOT_FOUND"));
        }

        return Ok(ApiResponse<DeviceInfoDto>.Ok(Server.Services.PairingService.MapToDto(device)));
    }

    [HttpGet("policies/screen-time/{deviceId:guid}")]
    public async Task<ActionResult<ApiResponse<ScreenTimePolicyDto?>>> GetScreenTimePolicy(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        if (!CanAccessDevice(deviceId))
        {
            return Forbid();
        }

        var policy = await dbContext.ScreenTimePolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.DeviceId == deviceId, cancellationToken);

        if (policy is null)
        {
            return Ok(ApiResponse<ScreenTimePolicyDto?>.Ok(null, "Chưa có chính sách thời gian sử dụng."));
        }

        IReadOnlyList<DailyScheduleRuleDto> rules;
        try
        {
            rules = JsonSerializer.Deserialize<List<DailyScheduleRuleDto>>(policy.ScheduleRulesJson) ?? [];
        }
        catch
        {
            rules = [];
        }

        var dto = new ScreenTimePolicyDto(
            policy.Id,
            policy.DeviceId,
            policy.IsEnabled,
            policy.DailyLimitMinutes,
            policy.WarningBeforeMinutes,
            policy.IsPaused,
            policy.PausedUntilUtc,
            rules,
            policy.UpdatedAtUtc);

        return Ok(ApiResponse<ScreenTimePolicyDto?>.Ok(dto));
    }

    [HttpGet("policies/apps/{deviceId:guid}")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AppPolicyDto>>>> GetAppPolicies(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        if (!CanAccessDevice(deviceId))
        {
            return Forbid();
        }

        var policies = await dbContext.AppPolicies
            .AsNoTracking()
            .Where(a => a.DeviceId == deviceId)
            .OrderBy(a => a.ApplicationName)
            .Select(a => new AppPolicyDto(
                a.Id,
                a.DeviceId,
                a.ApplicationName,
                a.Publisher,
                a.InstallLocation,
                a.Category,
                a.IsRestricted,
                a.IsNewApplication,
                a.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<AppPolicyDto>>.Ok(policies));
    }

    [HttpGet("notifications")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NotificationDto>>>> GetNotifications(
        [FromQuery] Guid? deviceId,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Notifications.AsNoTracking().AsQueryable();

        if (!User.IsInRole(nameof(DeviceRole.Admin)))
        {
            var callerId = GetCallerDeviceId();
            if (!callerId.HasValue)
            {
                return Forbid();
            }
            query = query.Where(n => n.TargetDeviceId == callerId.Value);
        }
        else if (deviceId.HasValue)
        {
            query = query.Where(n => n.TargetDeviceId == deviceId.Value);
        }

        var items = await query
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(n => new NotificationDto(
                n.Id,
                n.TargetDeviceId,
                n.Title,
                n.Message,
                n.SenderName,
                n.IsRead,
                n.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<NotificationDto>>.Ok(items));
    }

    [HttpGet("support-requests")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SupportRequestDto>>>> GetSupportRequests(
        [FromQuery] Guid? deviceId,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.SupportRequests.AsNoTracking().AsQueryable();

        if (!User.IsInRole(nameof(DeviceRole.Admin)))
        {
            var callerId = GetCallerDeviceId();
            if (!callerId.HasValue)
            {
                return Forbid();
            }
            query = query.Where(r => r.DeviceId == callerId.Value);
        }
        else if (deviceId.HasValue)
        {
            query = query.Where(r => r.DeviceId == deviceId.Value);
        }

        var items = await query
            .OrderByDescending(r => r.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(r => new SupportRequestDto(
                r.Id,
                r.DeviceId,
                r.Subject,
                r.Description,
                r.Status,
                r.SessionState,
                r.CreatedAtUtc,
                r.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<SupportRequestDto>>.Ok(items));
    }

    [HttpPost("support-requests")]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> CreateSupportRequest(
        [FromBody] CreateSupportRequestDto request,
        CancellationToken cancellationToken)
    {
        var callerId = GetCallerDeviceId();
        if (!callerId.HasValue)
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Description))
        {
            return BadRequest(ApiResponse<SupportRequestDto>.Fail(
                "Vui lòng nhập đầy đủ tiêu đề và mô tả yêu cầu hỗ trợ.", "INVALID_INPUT"));
        }

        var entity = new SupportRequest
        {
            DeviceId = callerId.Value,
            Subject = request.Subject.Trim(),
            Description = request.Description.Trim(),
            Status = SupportRequestStatus.Open,
            SessionState = SupportSessionState.None,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        dbContext.SupportRequests.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";
        await auditLogger.LogAsync(
            AuditEventType.SupportRequested,
            AuditStatus.Success,
            actor,
            $"Yêu cầu hỗ trợ mới: {entity.Subject}",
            deviceId: callerId.Value,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        var dto = new SupportRequestDto(
            entity.Id, entity.DeviceId, entity.Subject, entity.Description,
            entity.Status, entity.SessionState, entity.CreatedAtUtc, entity.UpdatedAtUtc);

        return Ok(ApiResponse<SupportRequestDto>.Ok(dto, "Đã gửi yêu cầu hỗ trợ kỹ thuật."));
    }

    [HttpPost("support-requests/{requestId:guid}/cancel")]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> CancelSupportRequest(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var entity = await dbContext.SupportRequests.FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (entity is null)
        {
            return NotFound(ApiResponse<SupportRequestDto>.Fail("Không tìm thấy yêu cầu hỗ trợ.", "NOT_FOUND"));
        }

        if (!CanAccessDevice(entity.DeviceId))
        {
            return Forbid();
        }

        entity.Status = SupportRequestStatus.Cancelled;
        entity.SessionState = SupportSessionState.EndedByClient;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";
        await auditLogger.LogAsync(
            AuditEventType.SupportSessionEnded,
            AuditStatus.CancelledByUser,
            actor,
            $"Đã hủy yêu cầu hỗ trợ: {entity.Subject}",
            deviceId: entity.DeviceId,
            cancellationToken: cancellationToken);

        var dto = new SupportRequestDto(
            entity.Id, entity.DeviceId, entity.Subject, entity.Description,
            entity.Status, entity.SessionState, entity.CreatedAtUtc, entity.UpdatedAtUtc);

        return Ok(ApiResponse<SupportRequestDto>.Ok(dto, "Đã hủy yêu cầu hỗ trợ."));
    }

    private Guid? GetCallerDeviceId()
    {
        var text = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        return Guid.TryParse(text, out var id) ? id : null;
    }

    private bool CanAccessDevice(Guid targetDeviceId)
    {
        if (User.IsInRole(nameof(DeviceRole.Admin)))
        {
            return true;
        }

        var callerId = GetCallerDeviceId();
        return callerId.HasValue && callerId.Value == targetDeviceId;
    }
}
