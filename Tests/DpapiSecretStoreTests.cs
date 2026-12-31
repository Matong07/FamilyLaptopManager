using System.Text;
using FamilyLaptopManager.Shared.Security;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class DpapiSecretStoreTests : IDisposable
{
    private readonly string _tempDir;

    public DpapiSecretStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "flm-dpapi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task SaveGetDelete_ProtectsSecretAtRestOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var store = new WindowsDpapiSecretStore(_tempDir, "FamilyLaptopManager.TestEntropy");
        const string key = "admin.device_token";
        const string secret = "flm_secret_token_never_plaintext_123456";

        await store.SaveSecretAsync(key, secret);

        // Xác nhận file lưu trên đĩa KHÔNG chứa văn bản thuần
        var files = Directory.GetFiles(_tempDir);
        Assert.Single(files);
        var rawText = Encoding.UTF8.GetString(File.ReadAllBytes(files[0]));
        Assert.DoesNotContain(secret, rawText);

        var loaded = await store.GetSecretAsync(key);
        Assert.Equal(secret, loaded);

        await store.DeleteSecretAsync(key);
        Assert.Null(await store.GetSecretAsync(key));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
