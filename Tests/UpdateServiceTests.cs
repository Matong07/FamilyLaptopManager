using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FamilyLaptopManager.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly UpdatePackageService _service;

    public UpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "flm-upd-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _service = new UpdatePackageService(NullLogger<UpdatePackageService>.Instance, _tempDir);
    }

    [Fact]
    public async Task StagePackage_RejectsHashMismatch_AndDeletesTempFile()
    {
        var (zipBytes, _) = BuildValidTestZip();
        var wrongHash = new string('a', 64);

        using var ms = new MemoryStream(zipBytes);
        var result = await _service.StagePackageAsync(ms, "update.zip", "1.2.0", wrongHash, "ADMIN-WIN11", null);

        Assert.False(result.Success);
        Assert.Equal("HASH_MISMATCH", result.ErrorCode);
        Assert.Null(_service.GetStagedUpdate());
    }

    [Fact]
    public async Task StagePackage_BlocksZipSlipTraversalPaths()
    {
        var (zipBytes, hash) = BuildCustomZip(new Dictionary<string, string>
        {
            ["Server/FamilyLaptopManager.Server.exe"] = "srv",
            ["Client/FamilyLaptopManager.Client.exe"] = "cli",
            ["../../evil.txt"] = "traversal"
        });

        using var ms = new MemoryStream(zipBytes);
        var result = await _service.StagePackageAsync(ms, "evil.zip", "1.2.0", hash, "ADMIN-WIN11", null);

        Assert.False(result.Success);
        Assert.Equal("INVALID_PACKAGE_PATHS", result.ErrorCode);
        Assert.Null(_service.GetStagedUpdate());
    }

    [Fact]
    public async Task StagePackage_RejectsZipMissingRequiredExecutables()
    {
        var (zipBytes, hash) = BuildCustomZip(new Dictionary<string, string>
        {
            ["readme.txt"] = "not a real update"
        });

        using var ms = new MemoryStream(zipBytes);
        var result = await _service.StagePackageAsync(ms, "random.zip", "1.2.0", hash, "ADMIN-WIN11", null);

        Assert.False(result.Success);
        Assert.Equal("INVALID_PACKAGE_CONTENT", result.ErrorCode);
    }

    [Fact]
    public async Task StageAndApplyDryRun_VerifiesSha256AndDetectsTamperingBeforeApply()
    {
        var (zipBytes, hash) = BuildValidTestZip();

        using (var ms = new MemoryStream(zipBytes))
        {
            var staged = await _service.StagePackageAsync(ms, "flm-v1.2.0.zip", "1.2.0", hash, "ADMIN-WIN11", "OTA support");
            Assert.True(staged.Success, staged.Message);
            Assert.Equal(hash, staged.Data!.Sha256);
        }

        // Kiểm tra phát hiện chỉnh sửa tệp sau khi stage (TOCTOU)
        var stagedInfo = _service.GetStagedUpdate()!;
        var stagedFile = Path.Combine(_tempDir, stagedInfo.FileName);
        await File.AppendAllTextAsync(stagedFile, "tampered");

        var tamperedApply = await _service.ScheduleApplyAsync(dryRun: true);
        Assert.False(tamperedApply.Success);
        Assert.Equal("HASH_REVERIFY_FAILED", tamperedApply.ErrorCode);
        Assert.Null(_service.GetStagedUpdate());

        // Stage lại bản hợp lệ và áp dụng dry-run thành công
        using (var ms2 = new MemoryStream(zipBytes))
        {
            var restaged = await _service.StagePackageAsync(ms2, "flm-v1.2.0.zip", "1.2.0", hash, "ADMIN-WIN11", null);
            Assert.True(restaged.Success);
        }

        var applied = await _service.ScheduleApplyAsync(dryRun: true);
        Assert.True(applied.Success, applied.Message);
        Assert.Equal("1.2.0", applied.Data!.TargetVersion);
        Assert.Equal(hash, applied.Data.Sha256Verified);
    }

    private static (byte[] Bytes, string Sha256) BuildValidTestZip() =>
        BuildCustomZip(new Dictionary<string, string>
        {
            ["Server/FamilyLaptopManager.Server.exe"] = "fake-server-binary",
            ["Client/FamilyLaptopManager.Client.exe"] = "fake-client-binary",
            ["update-client.ps1"] = "Write-Host 'ok'"
        });

    private static (byte[] Bytes, string Sha256) BuildCustomZip(Dictionary<string, string> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var kv in entries)
            {
                var entry = archive.CreateEntry(kv.Key);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(kv.Value);
            }
        }

        var bytes = ms.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return (bytes, hash);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }
}
