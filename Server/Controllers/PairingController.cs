using System.Net;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quy trình ghép nối thiết bị bằng mã dùng một lần (có thời hạn và khóa sau 5 lần nhập sai).
/// </summary>
[ApiController]
[Route("api/[controller]")]
public sealed class PairingController(
    PairingService pairingService,
    IAuditLogger auditLogger) : ControllerBase
{
    /// <summary>
    /// Tạo mã ghép nối dùng một lần.
    /// Chỉ chấp nhận yêu cầu từ chính máy cục bộ (loopback) hoặc từ Admin đã xác thực.
    /// </summary>
    [HttpPost("code")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<PairingCodeResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiResponse<PairingCodeResponseDto>>> CreatePairingCode(
        [FromBody] CreatePairingCodeRequestDto request,
        CancellationToken cancellationToken)
    {
        var remoteIp = NormalizeIp(HttpContext.Connection.RemoteIpAddress);
        var isLoopback = remoteIp is not null && IPAddress.IsLoopback(remoteIp);
        var isAdmin = User.Identity?.IsAuthenticated == true && User.IsInRole(nameof(DeviceRole.Admin));

        if (!isLoopback && !isAdmin)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Anonymous",
                "Từ chối tạo mã ghép nối từ thiết bị từ xa chưa có quyền Admin.",
                sourceIp: remoteIp?.ToString(),
                cancellationToken: cancellationToken);

            return StatusCode(
                StatusCodes.Status403Forbidden,
                ApiResponse<object>.Fail(
                    "Chỉ người dùng tại máy cục bộ hoặc Admin đã xác thực mới được tạo mã ghép nối.",
                    "FORBIDDEN"));
        }

        var actor = isAdmin
            ? (User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin")
            : "LocalOperator";

        var result = await pairingService.CreatePairingCodeAsync(
            request,
            actor,
            remoteIp?.ToString(),
            cancellationToken);

        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Hoàn tất ghép nối bằng mã dùng một lần. Token thiết bị chỉ trả về đúng một lần.
    /// </summary>
    [HttpPost("complete")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<CompletePairingResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<CompletePairingResponseDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<CompletePairingResponseDto>>> CompletePairing(
        [FromBody] CompletePairingRequestDto request,
        CancellationToken cancellationToken)
    {
        var remoteIp = NormalizeIp(HttpContext.Connection.RemoteIpAddress);
        var result = await pairingService.CompletePairingAsync(request, remoteIp?.ToString(), cancellationToken);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    private static IPAddress? NormalizeIp(IPAddress? ip) =>
        ip is not null && ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}
