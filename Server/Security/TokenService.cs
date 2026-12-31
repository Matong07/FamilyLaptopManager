using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Shared.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace FamilyLaptopManager.Server.Security;

/// <summary>
/// Cấp phát JWT access token ngắn hạn gắn chặt với DeviceId, Role và TokenVersion.
/// </summary>
public sealed class TokenService(
    JwtSigningKeyProvider keyProvider,
    IOptions<SecurityOptions> securityOptions)
{
    private readonly JwtSecurityTokenHandler _handler = new();

    public (string Token, DateTimeOffset ExpiresAtUtc) IssueAccessToken(PairedDevice device)
    {
        var options = securityOptions.Value;
        var now = DateTimeOffset.UtcNow;
        var lifetimeMinutes = Math.Clamp(options.AccessTokenLifetimeMinutes, 5, 1440);
        var expiresAt = now.AddMinutes(lifetimeMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, device.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(AuthConstants.ClaimDeviceId, device.Id.ToString()),
            new(AuthConstants.ClaimDeviceName, device.DeviceName),
            new(AuthConstants.ClaimTokenVersion, device.TokenVersion.ToString()),
            new(ClaimTypes.Role, device.Role.ToString())
        };

        var credentials = new SigningCredentials(keyProvider.GetSigningKey(), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: options.TokenIssuer,
            audience: options.TokenAudience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (_handler.WriteToken(token), expiresAt);
    }
}
