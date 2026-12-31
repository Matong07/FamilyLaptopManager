using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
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
/// Gửi thông báo văn bản từ Admin tới Client và đánh dấu đã đọc.
/// </summary>
[ApiController]
[Route("api/notifications")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class NotificationsController(
    FamilyManagerDbContext dbContext,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<NotificationDto>>> SendNotification(
        [FromBody] SendNotificationRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(ApiResponse<NotificationDto>.Fail(
                "Tiêu đề và nội dung thông báo không được để trống.", "INVALID_INPUT"));
        }

        var deviceExists = await dbContext.PairedDevices.AnyAsync(d => d.Id == request.TargetDeviceId, cancellationToken);
        if (!deviceExists)
        {
            return NotFound(ApiResponse<NotificationDto>.Fail("Không tìm thấy thiết bị đích.", "DEVICE_NOT_FOUND"));
        }

        var sender = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var entity = new NotificationMessage
        {
            TargetDeviceId = request.TargetDeviceId,
            Title = request.Title.Trim(),
            Message = request.Message.Trim(),
            SenderName = sender,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        dbContext.Notifications.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = new NotificationDto(
            entity.Id, entity.TargetDeviceId, entity.Title, entity.Message,
            entity.SenderName, entity.IsRead, entity.CreatedAtUtc);

        await hubContext.Clients.All.SendAsync("NotificationReceived", dto, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.NotificationSent,
            AuditStatus.Success,
            sender,
            $"Đã gửi thông báo: {entity.Title}",
            deviceId: entity.TargetDeviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<NotificationDto>.Ok(dto, "Đã gửi thông báo tới Client."));
    }

    [HttpPost("{notificationId:guid}/read")]
    public async Task<ActionResult<ApiResponse<NotificationDto>>> MarkAsRead(
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        var entity = await dbContext.Notifications.FirstOrDefaultAsync(n => n.Id == notificationId, cancellationToken);
        if (entity is null)
        {
            return NotFound(ApiResponse<NotificationDto>.Fail("Không tìm thấy thông báo.", "NOT_FOUND"));
        }

        var isAdmin = User.IsInRole(nameof(DeviceRole.Admin));
        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        if (!isAdmin && (!Guid.TryParse(callerIdText, out var callerId) || callerId != entity.TargetDeviceId))
        {
            return Forbid();
        }

        entity.IsRead = true;
        entity.ReadAtUtc = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var dto = new NotificationDto(
            entity.Id, entity.TargetDeviceId, entity.Title, entity.Message,
            entity.SenderName, entity.IsRead, entity.CreatedAtUtc);

        return Ok(ApiResponse<NotificationDto>.Ok(dto, "Đã đánh dấu đã đọc."));
    }
}
