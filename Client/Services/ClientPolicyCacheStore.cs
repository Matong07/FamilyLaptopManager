using System.IO;
using System.Text.Json;
using FamilyLaptopManager.Shared.DTOs;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Lưu cache cục bộ các chính sách hợp lệ đã tải từ Server để khi mất mạng
/// Client vẫn tiếp tục hoạt động an toàn và hiển thị rõ trạng thái mất kết nối.
/// </summary>
public sealed class ClientPolicyCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _cachePath;

    public ClientPolicyCacheStore(string? directoryOverride = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager")
            : directoryOverride;

        Directory.CreateDirectory(dir);
        _cachePath = Path.Combine(dir, "client_policy_cache.json");
    }

    public string CachePath => _cachePath;

    public async Task SaveAsync(ClientPolicySnapshotDto snapshot, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var tempPath = _cachePath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json, cancellationToken);
        File.Move(tempPath, _cachePath, overwrite: true);
    }

    public async Task<ClientPolicySnapshotDto?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_cachePath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(_cachePath, cancellationToken);
            return JsonSerializer.Deserialize<ClientPolicySnapshotDto>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        if (File.Exists(_cachePath))
        {
            File.Delete(_cachePath);
        }
    }
}
