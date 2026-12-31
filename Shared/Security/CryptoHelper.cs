using System.Security.Cryptography;
using System.Text;

namespace FamilyLaptopManager.Shared.Security;

/// <summary>
/// Tiện ích mật mã sử dụng CSPRNG và so sánh hằng thời gian (constant-time)
/// cho mã ghép nối dùng một lần, device token và khóa ký JWT.
/// </summary>
public static class CryptoHelper
{
    private const string HashPrefix = "v1";
    private const int SaltSizeBytes = 16;
    private const int DeviceTokenSizeBytes = 32; // 256-bit
    private const int SigningKeySizeBytes = 48;  // 384-bit (>= 256-bit cho HS256)

    // Bỏ qua các ký tự dễ nhầm: 0, O, 1, I
    private static readonly char[] PairingAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ".ToCharArray();

    /// <summary>
    /// Sinh mã ghép nối dùng một lần dạng XXXX-XXXX (8 ký tự, 40-bit entropy kết hợp TTL ngắn &amp; khóa sau 5 lần sai).
    /// </summary>
    public static string GeneratePairingCode()
    {
        Span<char> chars = stackalloc char[9];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = PairingAlphabet[RandomNumberGenerator.GetInt32(PairingAlphabet.Length)];
        }
        chars[4] = '-';
        for (var i = 5; i < 9; i++)
        {
            chars[i] = PairingAlphabet[RandomNumberGenerator.GetInt32(PairingAlphabet.Length)];
        }
        return new string(chars);
    }

    /// <summary>
    /// Chuẩn hóa mã ghép nối trước khi băm/kiểm tra (bỏ dấu gạch, khoảng trắng, viết hoa).
    /// </summary>
    public static string NormalizePairingCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return string.Empty;
        }

        return new string(rawCode
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());
    }

    /// <summary>
    /// Sinh device token ngẫu nhiên 256-bit dạng Base64Url.
    /// </summary>
    public static string GenerateDeviceToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(DeviceTokenSizeBytes);
        return Base64UrlEncode(bytes);
    }

    /// <summary>
    /// Sinh khóa ký JWT ngẫu nhiên 384-bit.
    /// </summary>
    public static byte[] GenerateSigningKeyBytes() =>
        RandomNumberGenerator.GetBytes(SigningKeySizeBytes);

    /// <summary>
    /// Băm chuỗi bí mật bằng SHA-256 kèm salt ngẫu nhiên 128-bit.
    /// Định dạng: v1:&lt;saltBase64&gt;:&lt;hashBase64&gt;.
    /// </summary>
    public static string HashSecret(string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var hash = ComputeSaltedSha256(salt, secret);
        return $"{HashPrefix}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Kiểm tra chuỗi bí mật với giá trị băm bằng so sánh hằng thời gian để chống timing attack.
    /// </summary>
    public static bool VerifySecret(string secret, string? storedHash)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        var parts = storedHash.Split(':');
        if (parts.Length != 3 || parts[0] != HashPrefix)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expectedHash = Convert.FromBase64String(parts[2]);
            var actualHash = ComputeSaltedSha256(salt, secret);
            return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Băm tên khóa thành tên tệp an toàn (không chứa ký tự đặc biệt hay lộ tên khóa).
    /// </summary>
    public static string ComputeStableKeyFileName(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToLowerInvariant() + ".sec";
    }

    private static byte[] ComputeSaltedSha256(byte[] salt, string secret)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        var combined = new byte[salt.Length + secretBytes.Length];
        Buffer.BlockCopy(salt, 0, combined, 0, salt.Length);
        Buffer.BlockCopy(secretBytes, 0, combined, salt.Length, secretBytes.Length);
        try
        {
            return SHA256.HashData(combined);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
