using System.Text.RegularExpressions;

namespace FamilyLaptopManager.Shared.Logging;

/// <summary>
/// Bộ lọc dữ liệu nhạy cảm trước khi ghi vào nhật ký có cấu trúc (không ghi bí mật, token, mật khẩu vào log).
/// </summary>
public static partial class SensitiveDataRedactor
{
    private static readonly string[] SensitiveKeys =
    [
        "password", "passwd", "pwd", "secret", "token", "jwt", "apikey", "api_key",
        "authorization", "credential", "pairingcode", "pairing_code", "pfx", "privatekey", "private_key"
    ];

    public static string Redact(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        var result = BearerRegex().Replace(message, "Bearer [REDACTED]");
        result = KeyValueSecretRegex().Replace(result, "$1=[REDACTED]");
        return result;
    }

    public static bool IsSensitiveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var lower = key.ToLowerInvariant();
        return SensitiveKeys.Any(s => lower.Contains(s, StringComparison.Ordinal));
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(
        @"\b(password|passwd|pwd|secret|token|access_token|refresh_token|api_key|apikey|pairing_code|pairingcode|private_key)\b\s*[:=]\s*""?[^""\s,;]+""?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();
}
