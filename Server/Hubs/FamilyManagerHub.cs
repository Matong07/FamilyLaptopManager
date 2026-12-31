using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Server.Hubs;

/// <summary>
/// SignalR Hub trung tâm cho giao tiếp thời gian thực giữa Admin và Client qua Radmin VPN.
/// Bắt buộc xác thực JWT hợp lệ và chưa bị thu hồi quyền.
/// Hỗ trợ heartbeat định kỳ và tự cập nhật IP Radmin VPN nếu thay đổi.
/// </summary>
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class FamilyManagerHub(
    FamilyManagerDbContext dbContext,
    IAuditLogger auditLogger,
    ILogger<FamilyManagerHub> logger) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
        var deviceName = Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "unknown";
        var deviceId = TryGetCallerDeviceId();

        if (deviceId.HasValue)
        {
            var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId.Value);
            if (device is not null)
            {
                device.Status = DeviceStatus.Online;
                device.LastSeenAtUtc = DateTimeOffset.UtcNow;
                device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
                if (!string.IsNullOrWhiteSpace(remoteIp))
                {
                    device.LastKnownVpnIp = remoteIp;
                }
                await dbContext.SaveChangesAsync();
            }

            await auditLogger.LogAsync(
                AuditEventType.DeviceConnected,
                AuditStatus.Success,
                deviceName,
                $"Thiết bị '{deviceName}' đã kết nối SignalR.",
                deviceId: deviceId,
                sourceIp: remoteIp);
        }

        logger.LogInformation("SignalR client connected: ConnectionId={ConnectionId} Device={Device} RemoteIp={RemoteIp}",
            Context.ConnectionId, deviceName, remoteIp ?? "unknown");

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var deviceName = Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "unknown";
        var deviceId = TryGetCallerDeviceId();

        if (deviceId.HasValue)
        {
            var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId.Value);
            if (device is not null)
            {
                device.Status = DeviceStatus.Disconnected;
                device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
                await dbContext.SaveChangesAsync();
            }

            await auditLogger.LogAsync(
                AuditEventType.DeviceDisconnected,
                exception is null ? AuditStatus.Success : AuditStatus.Failed,
                deviceName,
                exception is null
                    ? $"Thiết bị '{deviceName}' đã ngắt kết nối SignalR."
                    : $"Thiết bị '{deviceName}' mất kết nối SignalR: {exception.Message}",
                deviceId: deviceId);
        }

        logger.LogInformation("SignalR client disconnected: ConnectionId={ConnectionId} Device={Device} Error={Error}",
            Context.ConnectionId, deviceName, exception?.Message ?? "none");

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Heartbeat cơ bản trả về thời điểm UTC của Server để kiểm tra kết nối hai chiều.
    /// </summary>
    public Task<DateTimeOffset> Ping() => Task.FromResult(DateTimeOffset.UtcNow);

    /// <summary>
    /// Heartbeat định kỳ cập nhật LastSeenAtUtc và xử lý trường hợp IP Radmin VPN thay đổi.
    /// </summary>
    public async Task<DateTimeOffset> Heartbeat(string? currentVpnIp)
    {
        var now = DateTimeOffset.UtcNow;
        var deviceId = TryGetCallerDeviceId();

        if (deviceId.HasValue)
        {
            var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId.Value);
            if (device is not null && device.IsPaired && !device.IsRevoked)
            {
                device.Status = DeviceStatus.Online;
                device.LastSeenAtUtc = now;
                device.LastUpdatedAtUtc = now;

                if (!string.IsNullOrWhiteSpace(currentVpnIp) &&
                    !string.Equals(device.LastKnownVpnIp, currentVpnIp.Trim(), StringComparison.Ordinal))
                {
                    logger.LogInformation("Cập nhật IP Radmin VPN mới cho thiết bị {Device}: {OldIp} -> {NewIp}",
                        device.DeviceName, device.LastKnownVpnIp, currentVpnIp.Trim());
                    device.LastKnownVpnIp = currentVpnIp.Trim();
                }

                await dbContext.SaveChangesAsync();
            }
        }

        return now;
    }

    /// <summary>
    /// Client báo cáo trạng thái thời gian sử dụng Screen Time thực tế về Admin Dashboard.
    /// </summary>
    public async Task ReportScreenTimeUsage(ScreenTimeUsageStatusDto status)
    {
        var callerId = TryGetCallerDeviceId();
        if (!callerId.HasValue || callerId.Value != status.DeviceId)
        {
            return;
        }

        await Clients.Others.SendAsync("ScreenTimeUsageUpdated", status);
    }

    /// <summary>
    /// Chuyển tiếp khung hình chia sẻ màn hình CHỈ KHI:
    /// 1) Người gửi là thiết bị Client sở hữu yêu cầu hỗ trợ, VÀ
    /// 2) Phiên hỗ trợ trong SQLite đang ở trạng thái SupportSessionState.Active (Client đã chủ động chấp thuận).
    /// Mọi trường hợp khác bị từ chối và ghi vào nhật ký bảo mật.
    /// </summary>
    public async Task PublishSupportFrame(SupportScreenFrameDto frame)
    {
        const int maxBase64Chars = 1_500_000;
        var callerId = TryGetCallerDeviceId();
        var isClient = Context.User?.IsInRole(nameof(DeviceRole.Client)) == true;

        if (!isClient || !callerId.HasValue || callerId.Value != frame.DeviceId)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Unknown",
                "Từ chối gửi khung hình chia sẻ màn hình không đúng định danh Client.",
                deviceId: callerId);
            throw new HubException("CLIENT_IDENTITY_MISMATCH");
        }

        if (string.IsNullOrWhiteSpace(frame.JpegBase64) || frame.JpegBase64.Length > maxBase64Chars)
        {
            throw new HubException("INVALID_FRAME_SIZE");
        }

        var session = await dbContext.SupportRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == frame.SupportRequestId && r.DeviceId == callerId.Value);

        if (session is null || session.SessionState != SupportSessionState.Active)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client",
                "Chặn gửi khung hình vì phiên hỗ trợ KHÔNG ở trạng thái Active (chưa có chấp thuận hoặc đã kết thúc).",
                deviceId: callerId);
            throw new HubException("SUPPORT_SESSION_NOT_ACTIVE");
        }

        await Clients.Others.SendAsync("SupportFrameReceived", frame);
    }

    /// <summary>
    /// Chuyển tiếp lệnh điều khiển chuột / bàn phím từ xa (giống UltraViewer) CHỈ KHI:
    /// 1) Người gửi có vai trò Admin đã xác thực, VÀ
    /// 2) Phiên hỗ trợ trong SQLite đang ở trạng thái SupportSessionState.Active (Client đã bấm Chấp thuận).
    /// Tuyệt đối không ghi log nội dung phím bấm; chỉ ghi audit khi có truy cập trái phép.
    /// </summary>
    public async Task SendRemoteInput(RemoteInputCommandDto input)
    {
        var callerId = TryGetCallerDeviceId();
        var isAdmin = Context.User?.IsInRole(nameof(DeviceRole.Admin)) == true;

        if (!isAdmin || !callerId.HasValue)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Unknown",
                "Từ chối lệnh điều khiển từ xa vì thiết bị gửi không có quyền Admin.",
                deviceId: callerId);
            throw new HubException("ADMIN_ROLE_REQUIRED");
        }

        var session = await dbContext.SupportRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == input.SupportRequestId && r.DeviceId == input.TargetDeviceId);

        if (session is null || session.SessionState != SupportSessionState.Active)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                Context.User?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
                "Chặn lệnh điều khiển từ xa vì phiên hỗ trợ KHÔNG ở trạng thái Active (chưa có chấp thuận của Client hoặc đã kết thúc).",
                deviceId: input.TargetDeviceId);
            throw new HubException("SUPPORT_SESSION_NOT_ACTIVE");
        }

        var clampedX = double.IsFinite(input.NormalizedX) ? Math.Clamp(input.NormalizedX, 0.0, 1.0) : 0.0;
        var clampedY = double.IsFinite(input.NormalizedY) ? Math.Clamp(input.NormalizedY, 0.0, 1.0) : 0.0;
        var clampedWheel = Math.Clamp(input.WheelDelta, -1200, 1200);

        var sanitized = input with
        {
            NormalizedX = clampedX,
            NormalizedY = clampedY,
            WheelDelta = clampedWheel
        };

        await Clients.Others.SendAsync("RemoteInputReceived", sanitized);
    }

    /// <summary>
    /// Admin điều chỉnh mức FPS / độ phân giải / chất lượng JPEG trực tiếp trong phiên đang Active.
    /// </summary>
    public async Task UpdateSupportQuality(SupportStreamQualityDto quality)
    {
        var isAdmin = Context.User?.IsInRole(nameof(DeviceRole.Admin)) == true;
        if (!isAdmin)
        {
            throw new HubException("ADMIN_ROLE_REQUIRED");
        }

        var session = await dbContext.SupportRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == quality.SupportRequestId && r.DeviceId == quality.TargetDeviceId);

        if (session is null || session.SessionState != SupportSessionState.Active)
        {
            throw new HubException("SUPPORT_SESSION_NOT_ACTIVE");
        }

        var safe = quality with
        {
            TargetFps = Math.Clamp(quality.TargetFps, 5, 30),
            MaxWidthPx = Math.Clamp(quality.MaxWidthPx, 640, 1440),
            JpegQuality = Math.Clamp(quality.JpegQuality, 25, 85)
        };

        await Clients.Others.SendAsync("SupportQualityUpdated", safe);
    }

    private Guid? TryGetCallerDeviceId()
    {
        var text = Context.User?.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        return Guid.TryParse(text, out var id) ? id : null;
    }
}
