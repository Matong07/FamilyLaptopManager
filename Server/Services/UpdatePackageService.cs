using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using FamilyLaptopManager.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Quản lý tiếp nhận, xác minh toàn vẹn SHA-256, chống Zip-Slip và áp dụng an toàn
/// các gói cập nhật ứng dụng (.zip) do Admin đã xác thực gửi qua Radmin VPN.
/// </summary>
public sealed class UpdatePackageService
{
    private const long MaxPackageSizeBytes = 350L * 1024L * 1024L;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _stagingDir;
    private readonly string _metadataPath;
    private readonly ILogger<UpdatePackageService> _logger;

    public UpdatePackageService(ILogger<UpdatePackageService> logger, string? stagingDirectoryOverride = null)
    {
        _logger = logger;
        _stagingDir = string.IsNullOrWhiteSpace(stagingDirectoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager",
                "updates",
                "staged")
            : stagingDirectoryOverride;

        Directory.CreateDirectory(_stagingDir);
        _metadataPath = Path.Combine(_stagingDir, "staged_update.json");
    }

    public string CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.2.0";

    public StagedUpdateInfoDto? GetStagedUpdate()
    {
        if (!File.Exists(_metadataPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(_metadataPath);
            var info = JsonSerializer.Deserialize<StagedUpdateInfoDto>(json);
            if (info is null)
            {
                return null;
            }

            var zipPath = Path.Combine(_stagingDir, info.FileName);
            return File.Exists(zipPath) ? info : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<ApiResponse<StagedUpdateInfoDto>> StagePackageAsync(
        Stream packageStream,
        string originalFileName,
        string version,
        string expectedSha256,
        string stagedByAdmin,
        string? releaseNotes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Trim().Length > 32)
        {
            return ApiResponse<StagedUpdateInfoDto>.Fail("Phiên bản cập nhật không hợp lệ.", "INVALID_VERSION");
        }

        var normalizedExpected = NormalizeSha256(expectedSha256);
        if (normalizedExpected.Length != 64)
        {
            return ApiResponse<StagedUpdateInfoDto>.Fail(
                "Mã băm SHA-256 kỳ vọng phải gồm đúng 64 ký tự thập lục phân.",
                "INVALID_SHA256");
        }

        var safeFileName = $"flm-update-{SanitizeVersion(version)}.zip";
        var tempZipPath = Path.Combine(_stagingDir, $"incoming-{Guid.NewGuid():N}.zip.tmp");
        var finalZipPath = Path.Combine(_stagingDir, safeFileName);

        try
        {
            long totalBytes = 0;
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var outStream = File.Create(tempZipPath))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await packageStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    totalBytes += read;
                    if (totalBytes > MaxPackageSizeBytes)
                    {
                        return ApiResponse<StagedUpdateInfoDto>.Fail(
                            "Kích thước gói cập nhật vượt quá giới hạn 350 MB.",
                            "PACKAGE_TOO_LARGE");
                    }

                    sha.AppendData(buffer, 0, read);
                    await outStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                var actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(actualHash),
                        System.Text.Encoding.ASCII.GetBytes(normalizedExpected)))
                {
                    return ApiResponse<StagedUpdateInfoDto>.Fail(
                        $"Mã kiểm tra toàn vẹn SHA-256 không khớp (nhận được {actualHash[..12]}..., kỳ vọng {normalizedExpected[..12]}...). Gói đã bị hủy.",
                        "HASH_MISMATCH");
                }
            }

            // Kiểm tra cấu trúc ZIP an toàn (chống Zip-Slip và đảm bảo chứa đủ tệp nhị phân Server & Client)
            var validationError = ValidateZipStructure(tempZipPath);
            if (validationError is not null)
            {
                return ApiResponse<StagedUpdateInfoDto>.Fail(validationError.Value.Message, validationError.Value.Code);
            }

            // Dọn gói cũ trước khi lưu gói mới
            ClearStagedFilesInternal();
            File.Move(tempZipPath, finalZipPath, overwrite: true);

            var info = new StagedUpdateInfoDto(
                Version: version.Trim(),
                FileName: safeFileName,
                Sha256: normalizedExpected,
                FileSizeBytes: totalBytes,
                StagedByAdmin: stagedByAdmin,
                ReleaseNotes: string.IsNullOrWhiteSpace(releaseNotes) ? null : releaseNotes.Trim(),
                StagedAtUtc: DateTimeOffset.UtcNow);

            await File.WriteAllTextAsync(_metadataPath, JsonSerializer.Serialize(info, JsonOptions), cancellationToken);
            _logger.LogInformation("Đã tiếp nhận và xác minh gói cập nhật v{Version} ({Bytes} bytes, SHA256={Hash}).",
                info.Version, info.FileSizeBytes, info.Sha256);

            return ApiResponse<StagedUpdateInfoDto>.Ok(info, $"Đã tải và xác minh thành công gói cập nhật v{info.Version}.");
        }
        finally
        {
            if (File.Exists(tempZipPath))
            {
                try { File.Delete(tempZipPath); } catch { }
            }
        }
    }

    public bool CancelStagedUpdate()
    {
        var existed = File.Exists(_metadataPath);
        ClearStagedFilesInternal();
        return existed;
    }

    /// <summary>
    /// Xác minh lại SHA-256 tại thời điểm áp dụng, giải nén an toàn vào thư mục tạm
    /// và khởi chạy tiến trình PowerShell tách rời sau 3 giây để thay tệp nhị phân không làm mất TLS/DB/ghép nối.
    /// </summary>
    public async Task<ApiResponse<ApplyUpdateResponseDto>> ScheduleApplyAsync(
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var info = GetStagedUpdate();
        if (info is null)
        {
            return ApiResponse<ApplyUpdateResponseDto>.Fail("Không có gói cập nhật nào đang chờ áp dụng.", "NO_STAGED_UPDATE");
        }

        var zipPath = Path.Combine(_stagingDir, info.FileName);
        if (!File.Exists(zipPath))
        {
            return ApiResponse<ApplyUpdateResponseDto>.Fail("Tệp gói cập nhật không còn tồn tại.", "PACKAGE_MISSING");
        }

        // Xác minh lại SHA-256 để chống chỉnh sửa sau khi stage (TOCTOU)
        string recheckedHash;
        await using (var fs = File.OpenRead(zipPath))
        {
            var hashBytes = await SHA256.HashDataAsync(fs, cancellationToken);
            recheckedHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        if (!string.Equals(recheckedHash, info.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            ClearStagedFilesInternal();
            return ApiResponse<ApplyUpdateResponseDto>.Fail(
                "Xác minh lại SHA-256 trước khi áp dụng thất bại! Đã hủy gói cập nhật để bảo vệ hệ thống.",
                "HASH_REVERIFY_FAILED");
        }

        var validationError = ValidateZipStructure(zipPath);
        if (validationError is not null)
        {
            return ApiResponse<ApplyUpdateResponseDto>.Fail(validationError.Value.Message, validationError.Value.Code);
        }

        var extractDir = Path.Combine(_stagingDir, $"extracted-{Guid.NewGuid():N}");
        Directory.CreateDirectory(extractDir);
        SafeExtractZip(zipPath, extractDir);

        // Xác định thư mục cài đặt gốc (ví dụ C:\FamilyLaptopManager khi Server chạy trong C:\FamilyLaptopManager\Server\)
        var serverDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var installDir = Directory.GetParent(serverDir)?.FullName ?? serverDir;
        var updaterScript = Path.Combine(extractDir, "update-client.ps1");

        if (!dryRun && OperatingSystem.IsWindows())
        {
            if (!File.Exists(updaterScript))
            {
                return ApiResponse<ApplyUpdateResponseDto>.Fail(
                    "Gói cập nhật thiếu script update-client.ps1.",
                    "MISSING_UPDATER_SCRIPT");
            }

            // Chờ 3 giây để Server kịp trả phản hồi HTTP 200 OK và SignalR UpdateApplying trước khi dừng tiến trình.
            // Dùng -EncodedCommand để không bao giờ lỗi dấu nháy/khoảng trắng trong đường dẫn.
            var launcherScript = $"Start-Sleep -Seconds 3; & '{updaterScript.Replace("'", "''")}' -InstallDir '{installDir.Replace("'", "''")}'";
            var encodedLauncher = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(launcherScript));
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedLauncher}",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            });
        }

        ClearStagedFilesInternal(keepExtractedDir: extractDir);

        return ApiResponse<ApplyUpdateResponseDto>.Ok(
            new ApplyUpdateResponseDto(
                info.Version,
                recheckedHash,
                $"Đã xác minh SHA-256 và lên lịch cập nhật lên v{info.Version}. Server/Client sẽ tự khởi động lại sau vài giây.",
                DateTimeOffset.UtcNow),
            $"Đang áp dụng bản cập nhật v{info.Version}.");
    }

    private static (string Code, string Message)? ValidateZipStructure(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count == 0)
            {
                return ("INVALID_PACKAGE_CONTENT", "Gói cập nhật ZIP rỗng.");
            }

            var hasServerExe = false;
            var hasClientExe = false;
            var fakeRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "flm-zip-check")) + Path.DirectorySeparatorChar;

            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Contains("..", StringComparison.Ordinal) ||
                    Path.IsPathRooted(entry.FullName) ||
                    normalized.StartsWith('/'))
                {
                    return ("INVALID_PACKAGE_PATHS", $"Phát hiện đường dẫn không an toàn trong gói ZIP: {entry.FullName}");
                }

                var resolved = Path.GetFullPath(Path.Combine(fakeRoot, entry.FullName));
                if (!resolved.StartsWith(fakeRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return ("INVALID_PACKAGE_PATHS", $"Phát hiện đường dẫn thoát thư mục (Zip-Slip): {entry.FullName}");
                }

                if (normalized.Equals("Server/FamilyLaptopManager.Server.exe", StringComparison.OrdinalIgnoreCase))
                {
                    hasServerExe = true;
                }
                else if (normalized.Equals("Client/FamilyLaptopManager.Client.exe", StringComparison.OrdinalIgnoreCase))
                {
                    hasClientExe = true;
                }
            }

            if (!hasServerExe || !hasClientExe)
            {
                return ("INVALID_PACKAGE_CONTENT",
                    "Gói cập nhật phải chứa đủ Server/FamilyLaptopManager.Server.exe và Client/FamilyLaptopManager.Client.exe.");
            }

            return null;
        }
        catch (InvalidDataException)
        {
            return ("INVALID_ZIP", "Tệp tải lên không phải tệp nén ZIP hợp lệ.");
        }
    }

    private static void SafeExtractZip(string zipPath, string destinationDir)
    {
        var fullRoot = Path.GetFullPath(destinationDir);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var targetPath = Path.GetFullPath(Path.Combine(fullRoot, entry.FullName));
            if (!targetPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Chặn đường dẫn Zip-Slip: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }
            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private void ClearStagedFilesInternal(string? keepExtractedDir = null)
    {
        if (File.Exists(_metadataPath))
        {
            try { File.Delete(_metadataPath); } catch { }
        }

        foreach (var zip in Directory.GetFiles(_stagingDir, "flm-update-*.zip"))
        {
            try { File.Delete(zip); } catch { }
        }

        foreach (var dir in Directory.GetDirectories(_stagingDir, "extracted-*"))
        {
            if (keepExtractedDir is not null &&
                string.Equals(Path.GetFullPath(dir), Path.GetFullPath(keepExtractedDir), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static string NormalizeSha256(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var clean = input.Trim().Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
        return clean.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) ? clean : string.Empty;
    }

    private static string SanitizeVersion(string version)
    {
        var chars = version.Trim().Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-').ToArray();
        return chars.Length == 0 ? "unknown" : new string(chars);
    }
}
