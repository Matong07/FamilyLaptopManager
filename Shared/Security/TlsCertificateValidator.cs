using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace FamilyLaptopManager.Shared.Security;

/// <summary>
/// Xác minh chứng thư TLS nghiêm ngặt cho mạng riêng Radmin VPN.
/// Hỗ trợ xác minh theo OS Trusted Root HOẶC theo Local CA được ghim (CustomRootTrust).
/// TUYỆT ĐỐI không bỏ qua lỗi sai tên/IP (RemoteCertificateNameMismatch) hoặc thiếu chứng thư.
/// </summary>
public static class TlsCertificateValidator
{
    public static bool ValidateWithPinnedCa(
        X509Certificate? serverCertificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        X509Certificate2? pinnedCa)
    {
        if (sslPolicyErrors == SslPolicyErrors.None)
        {
            return true;
        }

        if (pinnedCa is null || serverCertificate is null)
        {
            return false;
        }

        // Chỉ cho phép xác minh lại bằng CustomRootTrust khi lỗi DUY NHẤT là chuỗi CA chưa có trong OS Root.
        // Tuyệt đối không bỏ qua RemoteCertificateNameMismatch (sai IP/SAN) hay RemoteCertificateNotAvailable.
        if (sslPolicyErrors != SslPolicyErrors.RemoteCertificateChainErrors)
        {
            return false;
        }

        X509Certificate2? ownedCert = null;
        var cert2 = serverCertificate as X509Certificate2;
        if (cert2 is null)
        {
            ownedCert = new X509Certificate2(serverCertificate);
            cert2 = ownedCert;
        }

        try
        {
            using var customChain = new X509Chain();
            customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            customChain.ChainPolicy.CustomTrustStore.Add(pinnedCa);
            customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            customChain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

            if (chain is not null)
            {
                foreach (var element in chain.ChainElements)
                {
                    if (!element.Certificate.Thumbprint.Equals(cert2.Thumbprint, StringComparison.OrdinalIgnoreCase))
                    {
                        customChain.ChainPolicy.ExtraStore.Add(element.Certificate);
                    }
                }
            }

            return customChain.Build(cert2);
        }
        finally
        {
            ownedCert?.Dispose();
        }
    }

    public static X509Certificate2? TryLoadPublicCertificate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var fullPath = Path.IsPathRooted(path)
            ? path
            : Path.Combine(AppContext.BaseDirectory, path);

        return File.Exists(fullPath) ? new X509Certificate2(fullPath) : null;
    }
}
