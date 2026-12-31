using System.Net;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Server.Security;

/// <summary>
/// Lớp bảo vệ bổ sung kiểm tra địa chỉ IP nguồn theo danh sách AllowedPeerAddresses.
/// Luôn nhớ: cùng mạng Radmin VPN không đủ để tin cậy thiết bị — xác thực token (Giai đoạn 2) vẫn bắt buộc.
/// </summary>
public sealed class PeerAddressGuardMiddleware(
    RequestDelegate next,
    IOptions<NetworkOptions> networkOptions,
    ILogger<PeerAddressGuardMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var allowed = networkOptions.Value.AllowedPeerAddresses;
        if (allowed is { Length: > 0 })
        {
            var remoteIp = context.Connection.RemoteIpAddress;
            if (remoteIp is not null)
            {
                var normalized = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp;
                var isLoopback = IPAddress.IsLoopback(normalized);
                var isAllowed = isLoopback || allowed.Any(a =>
                    IPAddress.TryParse(a, out var parsed) && parsed.Equals(normalized));

                if (!isAllowed)
                {
                    logger.LogWarning("Từ chối yêu cầu từ IP không nằm trong danh sách cho phép: {RemoteIp}", normalized);

                    var auditLogger = context.RequestServices.GetService<IAuditLogger>();
                    if (auditLogger is not null)
                    {
                        await auditLogger.LogAsync(
                            AuditEventType.AuthorizationDenied,
                            AuditStatus.Denied,
                            "NetworkGuard",
                            "Từ chối kết nối từ địa chỉ IP không được phép.",
                            sourceIp: normalized.ToString(),
                            cancellationToken: context.RequestAborted);
                    }

                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        ApiResponse<object>.Fail("Địa chỉ IP nguồn không được phép truy cập.", "PEER_IP_DENIED"),
                        context.RequestAborted);
                    return;
                }
            }
        }

        await next(context);
    }
}
