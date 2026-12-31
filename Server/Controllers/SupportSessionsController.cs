using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// Quản lý phiên hỗ trợ từ xa với cơ chế BẮT BUỘC chấp thuận rõ ràng từ người dùng Client.
/// Tuyệt đối không cho phép Admin tự kích hoạt phiên hỗ trợ mà không có đồng ý của Client.
/// </summary>
[ApiController]
[Route("api/support-requests")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class SupportSessionsController(
    FamilyManagerDbContext dbContext,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    /// <summary>
    /// Admin chủ động gửi lời mời mở phiên hỗ trợ &amp; điều khiển từ xa (giống UltraViewer).
    /// Trạng thái luôn là WaitingClientConsent — BẮT BUỘC người dùng Client bấm Chấp thuận mới được kích hoạt.
    /// </summary>
    [HttpPost("admin-invite")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> AdminInviteSession(
        [FromBody] AdminInitiateSupportRequestDto request,
        CancellationToken cancellationToken)
    {
        var device = await dbContext.PairedDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DeviceId && d.IsPaired && !d.IsRevoked, cancellationToken);
        if (device is null)
        {
            return NotFound(ApiResponse<SupportRequestDto>.Fail("Không tìm thấy thiết bị Client đang ghép nối.", "DEVICE_NOT_FOUND"));
        }

        var subject = string.IsNullOrWhiteSpace(request.Subject)
            ? "Hỗ trợ & điều khiển từ xa từ Admin"
            : request.Subject.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description)
            ? "Admin đề nghị mở phiên xem và điều khiển màn hình hỗ trợ (chỉ bắt đầu khi bạn bấm Chấp thuận)."
            : request.Description.Trim();

        var now = DateTimeOffset.UtcNow;
        var entity = new Server.Models.SupportRequest
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            Subject = subject.Length > 120 ? subject[..120] : subject,
            Description = description.Length > 600 ? description[..600] : description,
            Status = SupportRequestStatus.Acknowledged,
            SessionState = SupportSessionState.WaitingClientConsent,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        dbContext.SupportRequests.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = Map(entity);
        await hubContext.Clients.All.SendAsync("SupportSessionUpdated", dto, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.SupportSessionStarted,
            AuditStatus.PendingConsent,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Admin gửi lời mời mở phiên hỗ trợ & điều khiển từ xa '{entity.Subject}' (chờ Client chấp thuận).",
            deviceId: entity.DeviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<SupportRequestDto>.Ok(
            dto,
            "Đã gửi lời mời điều khiển từ xa sang máy Client. Đang chờ người dùng Client bấm Chấp thuận..."));
    }

    /// <summary>
    /// Admin đề nghị mở phiên hỗ trợ từ xa — trạng thái chuyển sang WaitingClientConsent.
    /// </summary>
    [HttpPost("{requestId:guid}/request-session")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> RequestSession(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var entity = await dbContext.SupportRequests.FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (entity is null)
        {
            return NotFound(ApiResponse<SupportRequestDto>.Fail("Không tìm thấy yêu cầu hỗ trợ.", "NOT_FOUND"));
        }

        entity.Status = SupportRequestStatus.Acknowledged;
        entity.SessionState = SupportSessionState.WaitingClientConsent;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = Map(entity);
        await hubContext.Clients.All.SendAsync("SupportSessionUpdated", dto, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.SupportSessionStarted,
            AuditStatus.PendingConsent,
            User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin",
            $"Đề nghị mở phiên hỗ trợ cho yêu cầu '{entity.Subject}' (chờ Client chấp thuận).",
            deviceId: entity.DeviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<SupportRequestDto>.Ok(dto, "Đã gửi đề nghị phiên hỗ trợ. Đang chờ người dùng Client chấp thuận."));
    }

    /// <summary>
    /// Chỉ người dùng Client sở hữu thiết bị mới được chấp thuận hoặc từ chối phiên hỗ trợ.
    /// Admin KHÔNG được phép tự gọi endpoint này để bỏ qua sự đồng ý của Client.
    /// </summary>
    [HttpPost("{requestId:guid}/consent")]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> SubmitClientConsent(
        Guid requestId,
        [FromBody] SupportSessionConsentDto request,
        CancellationToken cancellationToken)
    {
        if (!User.IsInRole(nameof(DeviceRole.Client)))
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Unknown",
                "Từ chối thao tác chấp thuận phiên hỗ trợ vì không phải người dùng Client.",
                sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken: cancellationToken);

            return StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse<SupportRequestDto>.Fail(
                    "Chỉ người dùng tại máy Client mới có quyền chấp thuận hoặc từ chối phiên hỗ trợ.",
                    "CLIENT_CONSENT_REQUIRED"));
        }

        var entity = await dbContext.SupportRequests.FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (entity is null)
        {
            return NotFound(ApiResponse<SupportRequestDto>.Fail("Không tìm thấy yêu cầu hỗ trợ.", "NOT_FOUND"));
        }

        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        if (!Guid.TryParse(callerIdText, out var callerId) || callerId != entity.DeviceId)
        {
            return Forbid();
        }

        if (entity.SessionState != SupportSessionState.WaitingClientConsent)
        {
            return BadRequest(ApiResponse<SupportRequestDto>.Fail(
                "Yêu cầu hỗ trợ hiện không ở trạng thái chờ chấp thuận.", "INVALID_SESSION_STATE"));
        }

        entity.SessionState = request.Accepted ? SupportSessionState.Active : SupportSessionState.RejectedByClient;
        entity.Status = request.Accepted ? SupportRequestStatus.InProgress : SupportRequestStatus.Acknowledged;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = Map(entity);
        await hubContext.Clients.All.SendAsync("SupportSessionUpdated", dto, cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";
        await auditLogger.LogAsync(
            request.Accepted ? AuditEventType.SupportSessionStarted : AuditEventType.SupportSessionEnded,
            request.Accepted ? AuditStatus.Success : AuditStatus.CancelledByUser,
            actor,
            request.Accepted
                ? $"Người dùng Client ĐÃ CHẤP THUẬN phiên hỗ trợ '{entity.Subject}'."
                : $"Người dùng Client ĐÃ TỪ CHỐI phiên hỗ trợ '{entity.Subject}'.",
            deviceId: entity.DeviceId,
            details: request.Note,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<SupportRequestDto>.Ok(
            dto,
            request.Accepted
                ? "Phiên hỗ trợ đã được kích hoạt (hiển thị chỉ báo trên Client)."
                : "Đã từ chối phiên hỗ trợ."));
    }

    /// <summary>
    /// Kết thúc phiên hỗ trợ bất kỳ lúc nào (ưu tiên quyền ngắt phiên ngay lập tức của Client).
    /// </summary>
    [HttpPost("{requestId:guid}/end-session")]
    public async Task<ActionResult<ApiResponse<SupportRequestDto>>> EndSession(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var entity = await dbContext.SupportRequests.FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (entity is null)
        {
            return NotFound(ApiResponse<SupportRequestDto>.Fail("Không tìm thấy yêu cầu hỗ trợ.", "NOT_FOUND"));
        }

        var isAdmin = User.IsInRole(nameof(DeviceRole.Admin));
        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        if (!isAdmin && (!Guid.TryParse(callerIdText, out var callerId) || callerId != entity.DeviceId))
        {
            return Forbid();
        }

        entity.SessionState = isAdmin ? SupportSessionState.EndedByAdmin : SupportSessionState.EndedByClient;
        entity.Status = SupportRequestStatus.Resolved;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = Map(entity);
        await hubContext.Clients.All.SendAsync("SupportSessionUpdated", dto, cancellationToken);

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? (isAdmin ? "Admin" : "Client");
        await auditLogger.LogAsync(
            AuditEventType.SupportSessionEnded,
            AuditStatus.Success,
            actor,
            $"Đã kết thúc phiên hỗ trợ '{entity.Subject}' bởi {actor}.",
            deviceId: entity.DeviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<SupportRequestDto>.Ok(dto, "Đã kết thúc phiên hỗ trợ."));
    }

    private static SupportRequestDto Map(Server.Models.SupportRequest r) =>
        new(r.Id, r.DeviceId, r.Subject, r.Description, r.Status, r.SessionState, r.CreatedAtUtc, r.UpdatedAtUtc);
}
