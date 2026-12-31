using System.Security.Cryptography;
using System.Text;
using FamilyLaptopManager.Shared.Interfaces;

namespace FamilyLaptopManager.Shared.Security;

/// <summary>
/// Kho lưu trữ bí mật an toàn sử dụng Windows DPAPI (ProtectedData) với DataProtectionScope.CurrentUser.
/// Không bao giờ lưu token, mật khẩu hoặc khóa ký dạng văn bản thuần trên ổ đĩa.
/// </summary>
public sealed class WindowsDpapiSecretStore : ISecretStore
{
    private readonly string _storageDirectory;
    private readonly byte[] _applicationEntropy;

    public WindowsDpapiSecretStore(string? storageDirectory = null, string entropyContext = "FamilyLaptopManager.Secrets.v1")
    {
        _storageDirectory = string.IsNullOrWhiteSpace(storageDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager",
                "secrets")
            : storageDirectory;

        _applicationEntropy = SHA256.HashData(Encoding.UTF8.GetBytes(entropyContext));
        Directory.CreateDirectory(_storageDirectory);
    }

    public Task SaveSecretAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsDpapiSecretStore chỉ hỗ trợ trên hệ điều hành Windows.");
        }

        var plainBytes = Encoding.UTF8.GetBytes(value);
        var keyEntropy = BuildKeyEntropy(key);
        try
        {
            var protectedBytes = ProtectedData.Protect(plainBytes, keyEntropy, DataProtectionScope.CurrentUser);
            var targetPath = GetFilePath(key);
            var tempPath = targetPath + ".tmp";
            File.WriteAllBytes(tempPath, protectedBytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            CryptographicOperations.ZeroMemory(keyEntropy);
        }

        return Task.CompletedTask;
    }

    public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsDpapiSecretStore chỉ hỗ trợ trên hệ điều hành Windows.");
        }

        var targetPath = GetFilePath(key);
        if (!File.Exists(targetPath))
        {
            return Task.FromResult<string?>(null);
        }

        var protectedBytes = File.ReadAllBytes(targetPath);
        var keyEntropy = BuildKeyEntropy(key);
        byte[]? plainBytes = null;
        try
        {
            plainBytes = ProtectedData.Unprotect(protectedBytes, keyEntropy, DataProtectionScope.CurrentUser);
            return Task.FromResult<string?>(Encoding.UTF8.GetString(plainBytes));
        }
        catch (CryptographicException)
        {
            return Task.FromResult<string?>(null);
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
            CryptographicOperations.ZeroMemory(keyEntropy);
        }
    }

    public Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var targetPath = GetFilePath(key);
        if (File.Exists(targetPath))
        {
            File.Delete(targetPath);
        }

        return Task.CompletedTask;
    }

    private string GetFilePath(string key) =>
        Path.Combine(_storageDirectory, CryptoHelper.ComputeStableKeyFileName(key));

    private byte[] BuildKeyEntropy(string key)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var combined = new byte[_applicationEntropy.Length + keyBytes.Length];
        Buffer.BlockCopy(_applicationEntropy, 0, combined, 0, _applicationEntropy.Length);
        Buffer.BlockCopy(keyBytes, 0, combined, _applicationEntropy.Length, keyBytes.Length);
        try
        {
            return SHA256.HashData(combined);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
        }
    }
}
