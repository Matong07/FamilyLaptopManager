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
/// API tự cập nhật ứng dụng an toàn qua chính kênh HTTPS + JWT trên Radmin VPN (cổng 5443).
/// Chỉ Admin đã xác thực được tải gói và kích hoạt áp dụng; mọi gói đều bắt buộc khớp SHA-256 và chống Zip-Slip.
/// </summary>
[ApiController]
[Route("api/admin/updates")]
[Authorize(Policy = AuthConstants.PolicyAuthenticatedDevice)]
public sealed class UpdatesController(
    UpdatePackageService updateService,
    IHubContext<FamilyManagerHub> hubContext,
    IAuditLogger auditLogger) : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<ApiResponse<UpdateStatusResponseDto>> GetStatus()
    {
        var dto = new UpdateStatusResponseDto(
            updateService.CurrentVersion,
            updateService.GetStagedUpdate(),
            DateTimeOffset.UtcNow);
        return Ok(ApiResponse<UpdateStatusResponseDto>.Ok(dto));
    }

    [HttpPost("stage")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    [RequestSizeLimit(350_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 350_000_000)]
    public async Task<ActionResult<ApiResponse<StagedUpdateInfoDto>>> StageUpdate(
        [FromForm] IFormFile? package,
        [FromForm] string version,
        [FromForm] string expectedSha256,
        [FromForm] string? releaseNotes,
        CancellationToken cancellationToken)
    {
        if (package is null || package.Length == 0)
        {
            return BadRequest(ApiResponse<StagedUpdateInfoDto>.Fail("Thiếu tệp gói cập nhật (.zip).", "MISSING_PACKAGE"));
        }

        var admin = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();

        await using var stream = package.OpenReadStream();
        var result = await updateService.StagePackageAsync(
            stream, package.FileName, version, expectedSha256, admin, releaseNotes, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.SettingsUpdated,
            result.Success ? AuditStatus.Success : AuditStatus.Failed,
            admin,
            result.Success
                ? $"Admin tải gói cập nhật v{result.Data!.Version} (SHA-256 hợp lệ, {result.Data.FileSizeBytes} bytes)."
                : $"Từ chối gói cập nhật v{version}: [{result.ErrorCode}] {result.Message}",
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        await hubContext.Clients.All.SendAsync("UpdateStaged", result.Data!, cancellationToken);
        return Ok(result);
    }

    [HttpPost("apply")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<ApplyUpdateResponseDto>>> ApplyStagedUpdate(
        CancellationToken cancellationToken)
    {
        var admin = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";
        var sourceIp = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await updateService.ScheduleApplyAsync(dryRun: false, cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.RemoteActionRequested,
            result.Success ? AuditStatus.Success : AuditStatus.Failed,
            admin,
            result.Success
                ? $"Admin kích hoạt tự cập nhật lên v{result.Data!.TargetVersion} (đã xác minh lại SHA-256)."
                : $"Kích hoạt cập nhật thất bại [{result.ErrorCode}]: {result.Message}",
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        await hubContext.Clients.All.SendAsync("UpdateApplying", result.Data!, cancellationToken);
        return Ok(result);
    }

    [HttpDelete("stage")]
    [Authorize(Policy = AuthConstants.PolicyAdminOnly)]
    public async Task<ActionResult<ApiResponse<object>>> CancelStagedUpdate(CancellationToken cancellationToken)
    {
        var removed = updateService.CancelStagedUpdate();
        var admin = User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Admin";

        await auditLogger.LogAsync(
            AuditEventType.SettingsUpdated,
            AuditStatus.Success,
            admin,
            removed ? "Admin đã hủy gói cập nhật đang chờ." : "Yêu cầu hủy gói cập nhật (không có gói nào đang chờ).",
            sourceIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken: cancellationToken);

        return Ok(ApiResponse<object>.Ok(new { cancelled = removed },
            removed ? "Đã xóa gói cập nhật đang chờ." : "Không có gói cập nhật nào đang chờ."));
    }
}
