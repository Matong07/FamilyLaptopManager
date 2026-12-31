using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Quản lý toàn bộ vòng đời ghép nối bằng mã dùng một lần, cấp/đổi/thu hồi token
/// và hủy ghép nối thiết bị. Mọi thao tác đều được ghi nhật ký (không ghi bí mật).
/// </summary>
public sealed class PairingService(
    FamilyManagerDbContext dbContext,
    TokenService tokenService,
    IAuditLogger auditLogger,
    IOptions<SecurityOptions> securityOptions)
{
    private const int DefaultMaxAttempts = 5;

    public async Task<ApiResponse<PairingCodeResponseDto>> CreatePairingCodeAsync(
        CreatePairingCodeRequestDto request,
        string actorName,
        string? sourceIp,
        CancellationToken cancellationToken = default)
    {
        if (request.TargetRole == DeviceRole.Unknown)
        {
            return ApiResponse<PairingCodeResponseDto>.Fail("Vai trò thiết bị không hợp lệ.", "INVALID_ROLE");
        }

        var now = DateTimeOffset.UtcNow;
        // Vô hiệu hóa các mã ghép nối cũ chưa dùng để chỉ tồn tại một phiên đang mở.
        var activeSessions = await dbContext.PairingSessions
            .Where(s => !s.IsUsed && !s.IsInvalidated && s.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);

        foreach (var old in activeSessions)
        {
            old.IsInvalidated = true;
        }

        var rawCode = CryptoHelper.GeneratePairingCode();
        var normalizedCode = CryptoHelper.NormalizePairingCode(rawCode);
        var ttlSeconds = Math.Clamp(securityOptions.Value.PairingCodeLifetimeSeconds, 60, 600);
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(ttlSeconds);

        var session = new PairingSession
        {
            CodeHash = CryptoHelper.HashSecret(normalizedCode),
            TargetRole = request.TargetRole,
            Label = request.Label?.Trim(),
            CreatedByActor = actorName,
            CreatedByIp = sourceIp,
            MaxAttempts = DefaultMaxAttempts,
            ExpiresAtUtc = expiresAt
        };

        dbContext.PairingSessions.Add(session);
        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.DevicePaired,
            AuditStatus.PendingConsent,
            actorName,
            $"Đã tạo mã ghép nối dùng một lần cho vai trò {request.TargetRole} (hết hạn sau {ttlSeconds}s).",
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        var response = new PairingCodeResponseDto(
            session.Id,
            rawCode,
            session.TargetRole,
            session.ExpiresAtUtc,
            session.MaxAttempts);

        return ApiResponse<PairingCodeResponseDto>.Ok(response, "Đã tạo mã ghép nối dùng một lần.");
    }

    public async Task<ApiResponse<CompletePairingResponseDto>> CompletePairingAsync(
        CompletePairingRequestDto request,
        string? sourceIp,
        CancellationToken cancellationToken = default)
    {
        var normalized = CryptoHelper.NormalizePairingCode(request.PairingCode);
        if (normalized.Length < 6)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Failed,
                request.DeviceName,
                "Thử ghép nối với mã không hợp lệ (quá ngắn).",
                sourceIp: sourceIp,
                cancellationToken: cancellationToken);
            return ApiResponse<CompletePairingResponseDto>.Fail("Mã ghép nối không hợp lệ.", "INVALID_PAIRING_CODE");
        }

        if (string.IsNullOrWhiteSpace(request.DeviceName))
        {
            return ApiResponse<CompletePairingResponseDto>.Fail("Tên thiết bị không được để trống.", "INVALID_DEVICE_NAME");
        }

        var now = DateTimeOffset.UtcNow;
        var session = await dbContext.PairingSessions
            .Where(s => !s.IsUsed && !s.IsInvalidated && s.ExpiresAtUtc > now)
            .OrderByDescending(s => s.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                request.DeviceName,
                "Không có phiên ghép nối nào đang hiệu lực hoặc mã đã hết hạn.",
                sourceIp: sourceIp,
                cancellationToken: cancellationToken);
            return ApiResponse<CompletePairingResponseDto>.Fail(
                "Mã ghép nối đã hết hạn hoặc không tồn tại.",
                "PAIRING_SESSION_EXPIRED");
        }

        if (!CryptoHelper.VerifySecret(normalized, session.CodeHash))
        {
            session.AttemptCount++;
            if (session.AttemptCount >= session.MaxAttempts)
            {
                session.IsInvalidated = true;
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                request.DeviceName,
                session.IsInvalidated
                    ? "Mã ghép nối đã bị khóa do nhập sai quá số lần cho phép."
                    : $"Nhập sai mã ghép nối ({session.AttemptCount}/{session.MaxAttempts}).",
                sourceIp: sourceIp,
                cancellationToken: cancellationToken);

            return ApiResponse<CompletePairingResponseDto>.Fail(
                session.IsInvalidated
                    ? "Mã ghép nối đã bị vô hiệu hóa do nhập sai quá nhiều lần. Vui lòng tạo mã mới trên Client."
                    : "Mã ghép nối không chính xác.",
                session.IsInvalidated ? "PAIRING_LOCKED" : "PAIRING_CODE_MISMATCH");
        }

        // Ghép nối hợp lệ: tạo token 256-bit mới, chỉ lưu bản băm trong SQLite.
        var plainDeviceToken = CryptoHelper.GenerateDeviceToken();
        var device = new PairedDevice
        {
            DeviceName = request.DeviceName.Trim(),
            WindowsUserName = request.WindowsUserName?.Trim() ?? string.Empty,
            OperatingSystem = request.OperatingSystem?.Trim() ?? string.Empty,
            Role = session.TargetRole,
            Status = DeviceStatus.Online,
            LastKnownVpnIp = !string.IsNullOrWhiteSpace(request.LastKnownVpnIp)
                ? request.LastKnownVpnIp.Trim()
                : (sourceIp ?? string.Empty),
            ServicePort = request.ServicePort > 0 && request.ServicePort <= 65535 ? request.ServicePort : 5443,
            CertificateThumbprint = string.IsNullOrWhiteSpace(request.CertificateThumbprint)
                ? null
                : request.CertificateThumbprint.Trim(),
            TokenHash = CryptoHelper.HashSecret(plainDeviceToken),
            TokenVersion = 1,
            IsPaired = true,
            IsRevoked = false,
            PairedAtUtc = now,
            LastSeenAtUtc = now,
            LastUpdatedAtUtc = now
        };

        session.IsUsed = true;
        session.UsedAtUtc = now;
        session.PairedDeviceId = device.Id;

        dbContext.PairedDevices.Add(device);
        await dbContext.SaveChangesAsync(cancellationToken);

        var (jwt, expiresAt) = tokenService.IssueAccessToken(device);

        await auditLogger.LogAsync(
            AuditEventType.DevicePaired,
            AuditStatus.Success,
            device.DeviceName,
            $"Đã ghép nối thành công thiết bị '{device.DeviceName}' với vai trò {device.Role}.",
            deviceId: device.Id,
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        var response = new CompletePairingResponseDto(
            device.Id,
            device.DeviceName,
            device.Role,
            plainDeviceToken,
            jwt,
            expiresAt,
            device.PairedAtUtc);

        return ApiResponse<CompletePairingResponseDto>.Ok(response, "Ghép nối thiết bị thành công.");
    }

    public async Task<ApiResponse<TokenResponseDto>> IssueTokenAsync(
        TokenRequestDto request,
        string? sourceIp,
        CancellationToken cancellationToken = default)
    {
        if (request.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(request.DeviceToken))
        {
            return ApiResponse<TokenResponseDto>.Fail("Thiếu thông tin xác thực thiết bị.", "INVALID_CREDENTIALS");
        }

        var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == request.DeviceId, cancellationToken);
        if (device is null || !device.IsPaired || device.IsRevoked)
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                device?.DeviceName ?? "Unknown",
                "Từ chối cấp token cho thiết bị chưa ghép nối hoặc đã bị thu hồi.",
                deviceId: request.DeviceId,
                sourceIp: sourceIp,
                cancellationToken: cancellationToken);
            return ApiResponse<TokenResponseDto>.Fail(
                "Thiết bị chưa ghép nối hoặc đã bị thu hồi quyền.",
                "DEVICE_UNAUTHORIZED");
        }

        if (!CryptoHelper.VerifySecret(request.DeviceToken, device.TokenHash))
        {
            await auditLogger.LogAsync(
                AuditEventType.AuthorizationDenied,
                AuditStatus.Denied,
                device.DeviceName,
                "Từ chối cấp token do token thiết bị không khớp.",
                deviceId: device.Id,
                sourceIp: sourceIp,
                cancellationToken: cancellationToken);
            return ApiResponse<TokenResponseDto>.Fail("Thông tin xác thực không hợp lệ.", "INVALID_CREDENTIALS");
        }

        device.LastSeenAtUtc = DateTimeOffset.UtcNow;
        device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;
        device.Status = DeviceStatus.Online;
        if (!string.IsNullOrWhiteSpace(request.CurrentVpnIp))
        {
            device.LastKnownVpnIp = request.CurrentVpnIp.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(sourceIp))
        {
            device.LastKnownVpnIp = sourceIp;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var (jwt, expiresAt) = tokenService.IssueAccessToken(device);

        await auditLogger.LogAsync(
            AuditEventType.AdminLogin,
            AuditStatus.Success,
            device.DeviceName,
            $"Đã cấp JWT access token cho thiết bị '{device.DeviceName}' ({device.Role}).",
            deviceId: device.Id,
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        return ApiResponse<TokenResponseDto>.Ok(
            new TokenResponseDto(device.Id, device.Role, jwt, expiresAt, device.TokenVersion),
            "Cấp token thành công.");
    }

    public async Task<ApiResponse<RotateTokenResponseDto>> RotateDeviceTokenAsync(
        Guid deviceId,
        string actorName,
        string? sourceIp,
        CancellationToken cancellationToken = default)
    {
        var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);
        if (device is null || !device.IsPaired || device.IsRevoked)
        {
            return ApiResponse<RotateTokenResponseDto>.Fail("Không tìm thấy thiết bị đang hoạt động.", "DEVICE_NOT_FOUND");
        }

        var newPlainToken = CryptoHelper.GenerateDeviceToken();
        device.TokenHash = CryptoHelper.HashSecret(newPlainToken);
        device.TokenVersion++;
        device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.TokenRevoked,
            AuditStatus.Success,
            actorName,
            $"Đã xoay vòng token cho thiết bị '{device.DeviceName}' (phiên bản mới: v{device.TokenVersion}).",
            deviceId: device.Id,
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        return ApiResponse<RotateTokenResponseDto>.Ok(
            new RotateTokenResponseDto(device.Id, newPlainToken, device.TokenVersion, device.LastUpdatedAtUtc.Value),
            "Đã đổi thông tin xác thực thành công. Token cũ đã bị vô hiệu.");
    }

    public async Task<ApiResponse<DeviceInfoDto>> RevokeDeviceAsync(
        Guid deviceId,
        string? reason,
        string actorName,
        string? sourceIp,
        CancellationToken cancellationToken = default)
    {
        var device = await dbContext.PairedDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);
        if (device is null)
        {
            return ApiResponse<DeviceInfoDto>.Fail("Không tìm thấy thiết bị.", "DEVICE_NOT_FOUND");
        }

        device.IsRevoked = true;
        device.IsPaired = false;
        device.Status = DeviceStatus.Disconnected;
        device.TokenVersion++;
        device.TokenHash = string.Empty;
        device.RevokedAtUtc = DateTimeOffset.UtcNow;
        device.RevocationReason = string.IsNullOrWhiteSpace(reason) ? "Thu hồi bởi quản trị viên" : reason.Trim();
        device.LastUpdatedAtUtc = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync(cancellationToken);

        await auditLogger.LogAsync(
            AuditEventType.DeviceUnpaired,
            AuditStatus.Success,
            actorName,
            $"Đã thu hồi quyền và hủy ghép nối thiết bị '{device.DeviceName}'.",
            deviceId: device.Id,
            details: device.RevocationReason,
            sourceIp: sourceIp,
            cancellationToken: cancellationToken);

        return ApiResponse<DeviceInfoDto>.Ok(MapToDto(device), "Đã thu hồi quyền ghép nối thiết bị.");
    }

    public async Task<bool> IsTokenActiveAsync(Guid deviceId, int tokenVersion, CancellationToken cancellationToken = default)
    {
        var device = await dbContext.PairedDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);

        return device is not null &&
               device.IsPaired &&
               !device.IsRevoked &&
               device.TokenVersion == tokenVersion;
    }

    public static DeviceInfoDto MapToDto(PairedDevice d) => new(
        d.Id,
        d.DeviceName,
        d.WindowsUserName,
        d.OperatingSystem,
        d.Role,
        d.Status,
        d.LastKnownVpnIp,
        d.ServicePort,
        d.IsPaired && !d.IsRevoked,
        d.PairedAtUtc,
        d.LastSeenAtUtc,
        d.LastUpdatedAtUtc);
}
