using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quản lý thiết bị đã ghép nối, xoay vòng token và thu hồi quyền.
/// Tất cả endpoint yêu cầu quyền Admin.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthConstants.PolicyAdminOnly)]
public sealed class DevicesController(
    FamilyManagerDbContext dbContext,
    PairingService pairingService) : ControllerBase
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
