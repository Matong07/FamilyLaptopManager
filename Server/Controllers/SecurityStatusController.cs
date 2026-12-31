using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace FamilyLaptopManager.Server.Controllers;

/// <summary>
/// API kiểm tra trạng thái bảo mật (Firewall, Defender, Windows Update, ổ đĩa)
/// và tiếp nhận yêu cầu thao tác bảo trì có xác nhận rõ ràng.
/// </summary>
[ApiController]
[Route("api/security")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class SecurityStatusController(
    SecurityStatusService securityStatusService,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<ApiResponse<SecurityStatusDto>>> GetStatus(CancellationToken cancellationToken)
    {
        var status = await securityStatusService.CheckStatusAsync(cancellationToken);
        return Ok(ApiResponse<SecurityStatusDto>.Ok(status));
    }

    [HttpPost("actions")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<RemoteActionResponseDto>>> RequestAction(
        [FromBody] RemoteActionRequestDto request,
        CancellationToken cancellationToken)
    {
        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();

        // Theo mô hình Administrator Authority: lệnh hợp lệ từ Admin đã xác thực được thực thi trực tiếp
        // (không yêu cầu Client bấm Yes/No). Restart/Shutdown luôn có đếm ngược an toàn 60 giây để lưu bài.
        const bool requiresConsent = false;

        var actionId = Guid.NewGuid();
        var status = AuditStatus.Success;
        var message = request.ActionType switch
        {
            RemoteActionType.LockScreen => "Đã gửi lệnh KHÓA MÀN HÌNH trực tiếp tới Client (không cần Client xác nhận).",
            RemoteActionType.Restart => "Đã gửi lệnh KHỞI ĐỘNG LẠI trực tiếp tới Client (đếm ngược an toàn 60 giây để lưu công việc).",
            RemoteActionType.Shutdown => "Đã gửi lệnh TẮT MÁY trực tiếp tới Client (đếm ngược an toàn 60 giây để lưu công việc).",
            _ => $"Yêu cầu {request.ActionType} đã được gửi trực tiếp tới Client."
        };

        await auditLogger.LogAsync(
            request.ActionType is RemoteActionType.DefenderQuickScan or RemoteActionType.CheckWindowsUpdate
                ? AuditEventType.SecurityScanRequested
                : AuditEventType.RemoteActionRequested,
            status,
            actor,
            $"Yêu cầu thao tác từ xa: {request.ActionType}",
            deviceId: request.TargetDeviceId == Guid.Empty ? null : request.TargetDeviceId,
            details: request.Reason,
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        var requestedAt = DateTimeOffset.UtcNow;
        var broadcast = new RemoteActionBroadcastDto(
            actionId,
            request.TargetDeviceId,
            request.ActionType,
            requiresConsent,
            actor,
            request.Reason,
            requestedAt);

        await hubContext.Clients.All.SendAsync("RemoteActionRequested", broadcast, cancellationToken);

        return Ok(ApiResponse<RemoteActionResponseDto>.Ok(
            new RemoteActionResponseDto(actionId, request.ActionType, requiresConsent, status, message, requestedAt),
            message));
    }

    /// <summary>
    /// Client báo cáo kết quả xác nhận hoặc từ chối thao tác bảo trì/hệ thống (LockScreen, Restart, Shutdown, Scan).
    /// </summary>
    [HttpPost("actions/decision")]
    public async Task<ActionResult<ApiResponse<RemoteActionDecisionDto>>> SubmitActionDecision(
        [FromBody] RemoteActionDecisionDto decision,
        CancellationToken cancellationToken)
    {
        var callerIdText = User.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
        var isAdmin = User.IsInRole(nameof(DeviceRole.Admin));
        if (!isAdmin && (!Guid.TryParse(callerIdText, out var callerId) || callerId != decision.DeviceId))
        {
            return Forbid();
        }

        var actor = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Client";
        var auditStatus = !decision.AcceptedByUser
            ? AuditStatus.CancelledByUser
            : decision.ExecutedSuccessfully ? AuditStatus.Success : AuditStatus.Failed;

        await auditLogger.LogAsync(
            AuditEventType.RemoteActionRequested,
            auditStatus,
            actor,
            $"Phản hồi lệnh {decision.ActionType}: {(decision.AcceptedByUser ? "Người dùng chấp thuận" : "Người dùng từ chối")} — {decision.Message}",
            deviceId: decision.DeviceId,
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        await hubContext.Clients.All.SendAsync("RemoteActionCompleted", decision, cancellationToken);

        return Ok(ApiResponse<RemoteActionDecisionDto>.Ok(decision, "Đã ghi nhận phản hồi lệnh từ Client."));
    }
}
