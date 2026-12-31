namespace FamilyLaptopManager.Server.Security;

/// <summary>
/// Hằng số phân quyền và claim JWT dùng nhất quán trên Server.
/// </summary>
public static class AuthConstants
{
    public const string PolicyAdminOnly = "AdminOnly";
    public const string PolicyAuthenticatedDevice = "AuthenticatedDevice";

    public const string ClaimDeviceId = "device_id";
    public const string ClaimDeviceName = "device_name";
    public const string ClaimTokenVersion = "token_ver";

    public const string JwtSigningKeyEnvVar = "FLM_JWT_SIGNING_KEY";
    public const string JwtSigningKeySecretName = "server.jwt.signing_key";
}
