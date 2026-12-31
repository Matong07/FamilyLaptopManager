using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Security;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace FamilyLaptopManager.Server.Security;

/// <summary>
/// Cung cấp khóa ký JWT 384-bit không hard-code trong source code.
/// Ưu tiên biến môi trường FLM_JWT_SIGNING_KEY; nếu chưa đặt sẽ tự sinh CSPRNG
/// và lưu an toàn qua kho bí mật (Windows DPAPI trên Windows).
/// </summary>
public sealed class JwtSigningKeyProvider
{
    private readonly byte[] _keyBytes;

    public JwtSigningKeyProvider(ISecretStore secretStore, ILogger<JwtSigningKeyProvider> logger)
    {
        var envKey = Environment.GetEnvironmentVariable(AuthConstants.JwtSigningKeyEnvVar);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(envKey.Trim());
            }
            catch (FormatException)
            {
                throw new InvalidOperationException(
                    $"Biến môi trường {AuthConstants.JwtSigningKeyEnvVar} phải là chuỗi Base64 hợp lệ tối thiểu 32 byte.");
            }

            if (decoded.Length < 32)
            {
                throw new InvalidOperationException(
                    $"Khóa ký trong {AuthConstants.JwtSigningKeyEnvVar} phải dài tối thiểu 32 byte (256-bit).");
            }

            _keyBytes = decoded;
            logger.LogInformation("Đã nạp khóa ký JWT từ biến môi trường {EnvVar}.", AuthConstants.JwtSigningKeyEnvVar);
            return;
        }

        var storedBase64 = secretStore.GetSecretAsync(AuthConstants.JwtSigningKeySecretName).GetAwaiter().GetResult();
        if (!string.IsNullOrWhiteSpace(storedBase64))
        {
            var decoded = Convert.FromBase64String(storedBase64);
            if (decoded.Length >= 32)
            {
                _keyBytes = decoded;
                logger.LogInformation("Đã nạp khóa ký JWT từ kho bí mật bảo vệ.");
                return;
            }
        }

        _keyBytes = CryptoHelper.GenerateSigningKeyBytes();
        secretStore.SaveSecretAsync(AuthConstants.JwtSigningKeySecretName, Convert.ToBase64String(_keyBytes))
            .GetAwaiter().GetResult();
        logger.LogInformation("Đã sinh mới và lưu an toàn khóa ký JWT (384-bit) trong kho bí mật.");
    }

    public SymmetricSecurityKey GetSigningKey() => new(_keyBytes);
}
