using System.Text.Json;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Bộ điều khiển mô hình Administrator-Controlled Device Management:
/// Admin (Windows 11) có quyền quản trị chính sách và cấu hình Client cao nhất trong phạm vi ứng dụng.
/// Không bao giờ tin cậy chỉ dựa trên IP Radmin VPN — luôn bắt buộc JWT, role Admin và TokenVersion hợp lệ.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class AdminAuthorityController(
    FamilyManagerDbContext dbContext,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    private const string ClientConfigKeyPrefix = "client_cfg:";

    /// <summary>
    /// Admin khôi phục quyền quản lý cho một thiết bị đã tạm thu hồi (cấp token mới, tăng TokenVersion).
    /// </summary>
    [HttpPost("devices/{deviceId:guid}/restore")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<RestoreDeviceResponseDto>>> RestoreDevice(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);
        if (device is null)
        {
            return NotFound(ApiResponse<RestoreDeviceResponseDto>.Fail("Không tìm thấy thiết bị.", "DEVICE_NOT_FOUND"));
        }

        var newPlainToken = CryptoHelper.GenerateDeviceToken();
        device.IsRevoked = false;
        device.IsPaired = true;
        device.RevokedAtUtc = null;
        device.RevocationReason = null;
        device.TokenHash = CryptoHelper.HashSecret(newPlainToken);
        device.TokenVersion++;
        device.Status = DeviceStatus.Offline;
        device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        await auditLogger.LogAsync(
            AuditEventType.DevicePaired,
            AuditStatus.Success,
            actor,
            $"Admin đã khôi phục quyền quản lý cho thiết bị '{device.DeviceName}' (phiên bản token mới: v{device.TokenVersion}).",
            deviceId: device.Id,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<RestoreDeviceResponseDto>.Ok(
            new RestoreDeviceResponseDto(device.Id, device.DeviceName, newPlainToken, device.TokenVersion, device.LastUpdatedAtUtc.Value),
            "Đã khôi phục quyền quản lý thiết bị. Token cũ vẫn vô hiệu."));
    }

    /// <summary>
    /// Đọc cấu hình vận hành từ xa của Client (Admin hoặc chính Client đó).
    /// </summary>
    [HttpGet("devices/{deviceId:guid}/config")]
    public async Task<ActionResult<ApiResponse<ClientRemoteConfigDto>>> GetClientConfig(
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        if (!CanReadDevice(deviceId))
        {
            return Forbid();
        }

        var setting = await dbContext.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == ClientConfigKeyPrefix + deviceId, cancellationToken);

        if (setting is null)
        {
            var defaultCfg = new ClientRemoteConfigDto(
                deviceId,
                HeartbeatIntervalSeconds: 15,
                TelemetryIntervalSeconds: 30,
                AllowOfflinePolicyEnforcement: true,
                AutoNotifyPolicyChanges: true,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedByAdmin: "SystemDefault");
            return Ok(ApiResponse<ClientRemoteConfigDto>.Ok(defaultCfg));
        }

        var parsed = JsonSerializer.Deserialize<ClientRemoteConfigDto>(setting.Value);
        return Ok(ApiResponse<ClientRemoteConfigDto>.Ok(parsed!));
    }

    /// <summary>
    /// Admin thay đổi cấu hình Client từ xa (không cần Client phê duyệt lại).
    /// Client nhận sự kiện SignalR "ClientConfigUpdated" sau khi xác thực Admin.
    /// </summary>
    [HttpPut("devices/{deviceId:guid}/config")]
    [HttpPost("devices/{deviceId:guid}/config")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<ClientRemoteConfigDto>>> UpdateClientConfig(
        Guid deviceId,
        [FromBody] UpdateClientRemoteConfigRequestDto request,
        CancellationToken cancellationToken)
    {
        var deviceExists = await dbContext.PairedDevices.AnyAsync(d => d.Id == deviceId, cancellationToken);
        if (!deviceExists)
        {
            return NotFound(ApiResponse<ClientRemoteConfigDto>.Fail("Không tìm thấy thiết bị.", "DEVICE_NOT_FOUND"));
        }

        var adminName = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var dto = new ClientRemoteConfigDto(
            deviceId,
            Math.Clamp(request.HeartbeatIntervalSeconds, 5, 300),
            Math.Clamp(request.TelemetryIntervalSeconds, 10, 600),
            request.AllowOfflinePolicyEnforcement,
            request.AutoNotifyPolicyChanges,
            DateTimeOffset.UtcNow,
            adminName);

        var key = ClientConfigKeyPrefix + deviceId;
        var json = JsonSerializer.Serialize(dto);
        var existing = await dbContext.AppSettings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (existing is null)
        {
            dbContext.AppSettings.Add(new AppSetting
            {
                Key = key,
                Value = json,
                Description = $"Cấu hình từ xa của thiết bị {deviceId}",
                UpdatedAtUtc = dto.UpdatedAtUtc
            });
        }
        else
        {
            existing.Value = json;
            existing.UpdatedAtUtc = dto.UpdatedAtUtc;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        await hubContext.Clients.All.SendAsync("ClientConfigUpdated", dto, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.SettingsUpdated,
            AuditStatus.Success,
            adminName,
            $"Admin cập nhật cấu hình từ xa cho Client (heartbeat={dto.HeartbeatIntervalSeconds}s, telemetry={dto.TelemetryIntervalSeconds}s, offlinePolicy={dto.AllowOfflinePolicyEnforcement}).",
            deviceId: deviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<ClientRemoteConfigDto>.Ok(dto, "Đã cập nhật cấu hình Client từ xa."));
    }

    /// <summary>
    /// Client báo cáo kết quả thực thi chính sách đã nhận từ Admin để Dashboard cập nhật trạng thái.
    /// </summary>
    [HttpPost("policies/execution-report")]
    public async Task<ActionResult<ApiResponse<PolicyExecutionResultDto>>> ReportPolicyExecution(
        [FromBody] PolicyExecutionResultDto report,
        CancellationToken cancellationToken)
    {
        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        var isAdmin = User.IsInRole(nameof(DeviceRole.Admin));
        if (!isAdmin && (!Guid.TryParse(callerIdText, out var callerId) || callerId != report.DeviceId))
        {
            return Forbid();
        }

        var normalized = report with { ExecutedAtUtc = report.ExecutedAtUtc ?? DateTimeOffset.UtcNow };
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";

        await auditLogger.LogAsync(
            AuditEventType.PolicyApplied,
            normalized.AppliedSuccessfully ? AuditStatus.Success : AuditStatus.Failed,
            actor,
            $"Kết quả áp dụng chính sách {normalized.PolicyType}: {normalized.Summary}",
            deviceId: normalized.DeviceId,
            details: normalized.ErrorCode,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        await hubContext.Clients.All.SendAsync("PolicyExecutionReported", normalized, cancellationToken);

        return Ok(ApiResponse<PolicyExecutionResultDto>.Ok(normalized, "Đã ghi nhận báo cáo thực thi chính sách."));
    }

    private bool CanReadDevice(Guid targetDeviceId)
    {
        if (User.IsInRole(nameof(DeviceRole.Admin)))
        {
            return true;
        }

        var text = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        return Guid.TryParse(text, out var id) && id == targetDeviceId;
    }
}
