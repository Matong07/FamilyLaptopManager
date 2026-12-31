using System.Net;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Cấp mới JWT access token ngắn hạn bằng DeviceId + DeviceToken đã ghép nối.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public sealed class AuthController(PairingService pairingService) : ControllerBase
{
    [HttpPost("token")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<TokenResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<TokenResponseDto>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ApiResponse<TokenResponseDto>>> IssueToken(
        [FromBody] TokenRequestDto request,
        CancellationToken cancellationToken)
    {
        var remoteIp = HttpContext.Connection.RemoteIpAddress;
        if (remoteIp is not null && remoteIp.IsIPv4MappedToIPv6)
        {
            remoteIp = remoteIp.MapToIPv4();
        }

        var result = await pairingService.IssueTokenAsync(request, remoteIp?.ToString(), cancellationToken);
        return result.Success ? Ok(result) : Unauthorized(result);
    }

    [HttpGet("me")]
    [Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
    public ActionResult<ApiResponse<object>> WhoAmI()
    {
        var info = new
        {
            deviceId = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value,
            deviceName = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value,
            role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value,
            tokenVersion = User.FindFirst(AuthConstants.ClaimTokenVersion)?.Value
        };

        return Ok(ApiResponse<object>.Ok(info, "Token hợp lệ."));
    }
}
