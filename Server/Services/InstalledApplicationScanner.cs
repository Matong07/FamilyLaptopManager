using System.Runtime.Versioning;
using FamilyLaptopManager.Shared.DTOs;
using Microsoft.Win32;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Liệt kê hợp lệ các ứng dụng đã cài đặt từ Windows Uninstall Registry (chỉ đọc).
/// Không đọc mật khẩu, dữ liệu cá nhân, tin nhắn hay lịch sử duyệt web.
/// </summary>
public sealed class InstalledApplicationScanner
{
    private const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWow64SubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyList<InstalledAppInfoDto> ScanInstalledApplications()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var results = new Dictionary<string, InstalledAppInfoDto>(StringComparer.OrdinalIgnoreCase);

        ReadHive(Registry.LocalMachine, UninstallSubKey, results);
        ReadHive(Registry.LocalMachine, UninstallWow64SubKey, results);
        ReadHive(Registry.CurrentUser, UninstallSubKey, results);

        return results.Values
            .OrderBy(a => a.ApplicationName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [SupportedOSPlatform("windows")]
    private static void ReadHive(
        RegistryKey root,
        string subKeyPath,
        Dictionary<string, InstalledAppInfoDto> results)
    {
        try
        {
            using var uninstallKey = root.OpenSubKey(subKeyPath, writable: false);
            if (uninstallKey is null)
            {
                return;
            }

            foreach (var name in uninstallKey.GetSubKeyNames())
            {
                try
                {
                    using var appKey = uninstallKey.OpenSubKey(name, writable: false);
                    if (appKey is null)
                    {
                        continue;
                    }

                    // Bỏ qua thành phần cập nhật hệ thống (SystemComponent = 1)
                    if (appKey.GetValue("SystemComponent") is int sys && sys == 1)
                    {
                        continue;
                    }

                    var displayName = appKey.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    var trimmedName = displayName.Trim();
                    if (results.ContainsKey(trimmedName))
                    {
                        continue;
                    }

                    var publisher = (appKey.GetValue("Publisher") as string)?.Trim();
                    var installLocation = (appKey.GetValue("InstallLocation") as string)?.Trim();

                    results[trimmedName] = new InstalledAppInfoDto(
                        trimmedName,
                        string.IsNullOrWhiteSpace(publisher) ? null : publisher,
                        string.IsNullOrWhiteSpace(installLocation) ? null : installLocation);
                }
                catch
                {
                    // Bỏ qua khóa registry không đọc được.
                }
            }
        }
        catch
        {
            // Bỏ qua nếu nhánh registry không tồn tại hoặc bị hạn chế quyền.
        }
    }
}
