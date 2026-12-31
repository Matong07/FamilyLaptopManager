using Microsoft.Win32;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Quản lý tùy chọn tự khởi động cùng Windows (mặc định TẮT — chỉ bật khi người dùng chủ động chọn).
/// Sử dụng khóa người dùng hiện tại HKCU\...\Run để minh bạch và không cần quyền ghi hệ thống ngầm.
/// </summary>
public sealed class StartupRegistrationService
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FamilyLaptopManager.Client";

    public bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        var existing = key?.GetValue(ValueName) as string;
        return !string.IsNullOrWhiteSpace(existing);
    }

    public void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(ValueName, $"\"{exePath}\"");
            }
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
