using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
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
/// Quản lý thiết bị đã ghép nối, đổi tên gợi nhớ, xoay vòng token và thu hồi quyền.
/// Tất cả endpoint yêu cầu quyền Admin.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthConstants.PolicyAdminOnly)]
public sealed class DevicesController(
    FamilyManagerDbContext dbContext,
    PairingService pairingService,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DeviceInfoDto>>>> GetDevices(
        CancellationToken cancellationToken)
    {
        var devices = await dbContext.PairedDevices
            .AsNoTracking()
            .OrderByDescending(d => d.PairedAtUtc)
            .ToListAsync(cancellationToken);

        IReadOnlyList<DeviceInfoDto> result = devices.Select(PairingService.MapToDto).ToList();
        return Ok(ApiResponse<IReadOnlyList<DeviceInfoDto>>.Ok(result));
    }

    [HttpPost("{deviceId:guid}/rename")]
    public async Task<ActionResult<ApiResponse<DeviceInfoDto>>> RenameDevice(
        Guid deviceId,
        [FromBody] RenameDeviceRequestDto request,
        CancellationToken cancellationToken)
    {
        var newName = (request.NewDeviceName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName.Length > 80)
        {
            return BadRequest(ApiResponse<DeviceInfoDto>.Fail(
                "Tên thiết bị phải dài từ 1 đến 80 ký tự.",
                "INVALID_DEVICE_NAME"));
        }

        var device = await dbContext.PairedDevices
            .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);
        if (device is null)
        {
            return NotFound(ApiResponse<DeviceInfoDto>.Fail(
                "Không tìm thấy thiết bị cần đổi tên.",
                "DEVICE_NOT_FOUND"));
        }

        var oldName = device.DeviceName;
        device.DeviceName = newName;
        device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = PairingService.MapToDto(device);
        await hubContext.Clients.All.SendAsync("DeviceRenamed", dto, cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        await auditLogger.LogAsync(
            AuditEventType.SettingsUpdated,
            AuditStatus.Success,
            actor,
            $"Admin đổi tên hiển thị thiết bị từ '{oldName}' thành '{newName}'.",
            deviceId: device.Id,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<DeviceInfoDto>.Ok(dto, $"Đã đổi tên thiết bị thành '{newName}'."));
    }

    [HttpPost("{deviceId:guid}/rotate-token")]
    public async Task<ActionResult<ApiResponse<RotateTokenResponseDto>>> RotateToken(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await pairingService.RotateDeviceTokenAsync(deviceId, actor, sourceIp, cancellationToken);
        return result.Success ? Ok(result) : NotFound(result);
    }

    [HttpPost("{deviceId:guid}/revoke")]
    public async Task<ActionResult<ApiResponse<DeviceInfoDto>>> RevokeDevice(
        Guid deviceId,
        [FromBody] RevokeDeviceRequestDto? request,
        CancellationToken cancellationToken)
    {
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await pairingService.RevokeDeviceAsync(deviceId, request?.Reason, actor, sourceIp, cancellationToken);
        return result.Success ? Ok(result) : NotFound(result);
    }

    [HttpDelete("{deviceId:guid}")]
    public async Task<ActionResult<ApiResponse<DeviceInfoDto>>> UnpairDevice(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        var result = await pairingService.RevokeDeviceAsync(
            deviceId,
            "Hủy ghép nối từ giao diện Admin",
            actor,
            sourceIp,
            cancellationToken);
        return result.Success ? Ok(result) : NotFound(result);
    }
}
