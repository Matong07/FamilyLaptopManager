using System.Text.Json;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.Network;

/// <summary>
/// Cấu hình kết nối không nhạy cảm được lưu cục bộ trên Admin hoặc Client.
/// Tuyệt đối KHÔNG lưu token, mật khẩu hay mã ghép nối trong tệp này (dùng WindowsDpapiSecretStore cho bí mật).
/// </summary>
public sealed class SavedConnectionProfile
{
    public NetworkTransportMode TransportMode { get; set; } = NetworkTransportMode.RadminVpnDirect;
    public string TargetHost { get; set; } = string.Empty;
    public int Port { get; set; } = 5443;
    public string AllowedAdminIp { get; set; } = string.Empty;
    public Guid? PairedDeviceId { get; set; }
    public string? PairedDeviceName { get; set; }
    public DateTimeOffset? LastConnectedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Đọc/ghi cấu hình kết nối không nhạy cảm (JSON) dưới %LocalAppData%\FamilyLaptopManager.
/// </summary>
public sealed class ConnectionConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;

    public ConnectionConfigStore(string profileName = "admin", string? directoryOverride = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(directoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager")
            : directoryOverride;

        Directory.CreateDirectory(baseDir);
        var safeName = new string(profileName.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "default";
        }

        _filePath = Path.Combine(baseDir, $"{safeName}_connection.json");
    }

    public string FilePath => _filePath;

    public async Task<SavedConnectionProfile> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
        {
            return new SavedConnectionProfile();
        }

        try
        {
            var json = await File.ReadAllTextAsync(_filePath, cancellationToken);
            return JsonSerializer.Deserialize<SavedConnectionProfile>(json, JsonOptions) ?? new SavedConnectionProfile();
        }
        catch
        {
            return new SavedConnectionProfile();
        }
    }

    public async Task SaveAsync(SavedConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        profile.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        var tempPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(tempPath, json, cancellationToken);
        File.Move(tempPath, _filePath, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(_filePath))
        {
            File.Delete(_filePath);
        }
    }
}
