using System.Reflection;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Endpoint kiểm tra tình trạng dịch vụ cục bộ qua Radmin VPN.
/// Chỉ trả về trạng thái tối thiểu, không tiết lộ dữ liệu nhạy cảm khi chưa xác thực.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public sealed class HealthController(
    FamilyManagerDbContext dbContext,
    IVpnInterfaceDetector vpnDetector,
    IOptions<NetworkOptions> networkOptions) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<HealthCheckResponseDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthCheckResponseDto>>> GetHealth(CancellationToken cancellationToken)
    {
        var dbReady = false;
        try
        {
            dbReady = await dbContext.Database.CanConnectAsync(cancellationToken);
        }
        catch
        {
            dbReady = false;
        }

        var vpnInterface = vpnDetector.DetectPreferredVpnInterface(networkOptions.Value.PreferredVpnInterfaceName);
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";

        var payload = new HealthCheckResponseDto(
            ServiceName: "FamilyLaptopManager.Server",
            Version: version,
            Status: dbReady ? "Healthy" : "Degraded",
            TransportMode: networkOptions.Value.TransportMode,
            DatabaseReady: dbReady,
            VpnInterfaceDetected: vpnInterface is not null,
            ServerTimeUtc: DateTimeOffset.UtcNow);

        return Ok(ApiResponse<HealthCheckResponseDto>.Ok(payload, dbReady ? "Service healthy" : "Database unavailable"));
    }
}
