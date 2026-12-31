using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Truy vấn nhật ký quản trị có hỗ trợ lọc theo thời gian, loại sự kiện và trạng thái (mục 7).
/// Admin xem toàn bộ; Client chỉ xem sự kiện liên quan đến chính thiết bị của mình.
/// </summary>
[ApiController]
[Route("api/audit-logs")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class AuditLogsController(FamilyManagerDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AuditLogDto>>>> GetLogs(
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] AuditEventType? eventType,
        [FromQuery] AuditStatus? status,
        [FromQuery] Guid? deviceId,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.AuditLogs.AsNoTracking().AsQueryable();

        var isAdmin = User.IsInRole(nameof(DeviceRole.Admin));
        if (!isAdmin)
        {
            var callerDeviceIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
            if (!Guid.TryParse(callerDeviceIdText, out var callerDeviceId))
            {
                return Forbid();
            }
            query = query.Where(l => l.DeviceId == callerDeviceId);
        }
        else if (deviceId.HasValue)
        {
            query = query.Where(l => l.DeviceId == deviceId.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(l => l.TimestampUtc >= fromUtc.Value);
        }
        if (toUtc.HasValue)
        {
            query = query.Where(l => l.TimestampUtc <= toUtc.Value);
        }
        if (eventType.HasValue)
        {
            query = query.Where(l => l.EventType == eventType.Value);
        }
        if (status.HasValue)
        {
            query = query.Where(l => l.Status == status.Value);
        }

        var safeLimit = Math.Clamp(limit, 1, 500);
        var entries = await query
            .OrderByDescending(l => l.TimestampUtc)
            .Take(safeLimit)
            .Select(l => new AuditLogDto(
                l.Id,
                l.EventType,
                l.Status,
                l.ActorName,
                l.DeviceId,
                l.Summary,
                l.Details,
                l.SourceIp,
                l.TimestampUtc))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<AuditLogDto>>.Ok(entries));
    }
}
