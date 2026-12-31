using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// API trả về thông số phần cứng thực tế (luôn kèm thời điểm đo CapturedAtUtc).
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class TelemetryController(
    SystemTelemetryService telemetryService,
    FamilyManagerDbContext dbContext) : ControllerBase
{
    [HttpGet("current")]
    public async Task<ActionResult<ApiResponse<DeviceDashboardSnapshotDto>>> GetCurrent(
        CancellationToken cancellationToken)
    {
        var snapshot = await telemetryService.CaptureSnapshotAsync(cancellationToken);

        // Ưu tiên hiển thị tên gợi nhớ do Admin đặt cho máy Client trong SQLite (nếu đã ghép nối)
        var pairedClient = await dbContext.PairedDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Role == DeviceRole.Client && d.IsPaired && !d.IsRevoked, cancellationToken);
        if (pairedClient is not null && !string.IsNullOrWhiteSpace(pairedClient.DeviceName))
        {
            snapshot = snapshot with { DeviceName = pairedClient.DeviceName };
        }

        // Lưu vào lịch sử nếu caller là thiết bị đã ghép nối hợp lệ.
        var callerDeviceIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        if (Guid.TryParse(callerDeviceIdText, out var deviceId))
        {
            var exists = await dbContext.PairedDevices.AnyAsync(d => d.Id == deviceId, cancellationToken);
            if (exists)
            {
                dbContext.TelemetryRecords.Add(new DeviceTelemetryRecord
                {
                    DeviceId = deviceId,
                    CpuUsagePercent = snapshot.CpuUsagePercent,
                    RamUsedMb = snapshot.RamUsedMb,
                    RamTotalMb = snapshot.RamTotalMb,
                    DiskFreeGb = snapshot.DiskFreeGb,
                    DiskTotalGb = snapshot.DiskTotalGb,
                    BatteryPercent = snapshot.BatteryPercent,
                    IsCharging = snapshot.IsCharging,
                    UptimeSeconds = snapshot.UptimeSeconds,
                    CapturedAtUtc = snapshot.CapturedAtUtc
                });
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        return Ok(ApiResponse<DeviceDashboardSnapshotDto>.Ok(snapshot));
    }

    [HttpGet("history")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TelemetrySnapshotDto>>>> GetHistory(
        [FromQuery] Guid? deviceId,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.TelemetryRecords.AsNoTracking().AsQueryable();
        if (deviceId.HasValue)
        {
            query = query.Where(t => t.DeviceId == deviceId.Value);
        }

        var items = await query
            .OrderByDescending(t => t.CapturedAtUtc)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(t => new TelemetrySnapshotDto(
                t.DeviceId,
                t.CpuUsagePercent,
                t.RamUsedMb,
                t.RamTotalMb,
                t.DiskFreeGb,
                t.DiskTotalGb,
                t.BatteryPercent,
                t.IsCharging,
                t.UptimeSeconds,
                DeviceStatus.Online,
                t.CapturedAtUtc))
            .ToListAsync(cancellationToken);

        return Ok(ApiResponse<IReadOnlyList<TelemetrySnapshotDto>>.Ok(items));
    }
}
