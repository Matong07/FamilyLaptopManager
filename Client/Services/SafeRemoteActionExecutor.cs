using System.Diagnostics;
using System.Runtime.InteropServices;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Thực thi trực tiếp các lệnh bảo trì &amp; quản trị hợp lệ từ Admin đã xác thực JWT.
/// - LockScreen: khóa màn hình ngay (không làm mất dữ liệu đang mở).
/// - Restart/Shutdown: đếm ngược an toàn 60 giây kèm thông báo Windows để người dùng kịp lưu tài liệu (không cần bấm xác nhận).
/// </summary>
public static class SafeRemoteActionExecutor
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    public static RemoteActionDecisionDto ExecuteAdminCommand(
        Guid localDeviceId,
        RemoteActionBroadcastDto action,
        Action<string, string>? trayNotifier = null)
    {
        var now = DateTimeOffset.UtcNow;

        try
        {
            switch (action.ActionType)
            {
                case RemoteActionType.LockScreen:
                    trayNotifier?.Invoke("Admin đã khóa màn hình", $"Lệnh từ {action.RequestedByAdmin}. Đang khóa màn hình...");
                    LockWorkStation();
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, true, "Đã khóa màn hình trực tiếp theo lệnh Admin.", now);

                case RemoteActionType.Restart:
                    trayNotifier?.Invoke(
                        "Admin yêu cầu khởi động lại máy",
                        "Máy sẽ tự khởi động lại sau 60 giây. Vui lòng lưu toàn bộ bài học/tài liệu ngay!");
                    Process.Start(new ProcessStartInfo(
                        "shutdown",
                        "/r /t 60 /c \"Family Laptop Manager: Admin yêu cầu khởi động lại máy sau 60 giây. Hãy lưu công việc đang mở!\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, true, "Đã kích hoạt đếm ngược khởi động lại 60 giây theo lệnh Admin.", now);

                case RemoteActionType.Shutdown:
                    trayNotifier?.Invoke(
                        "Admin yêu cầu tắt máy",
                        "Máy sẽ tự tắt sau 60 giây. Vui lòng lưu toàn bộ bài học/tài liệu ngay!");
                    Process.Start(new ProcessStartInfo(
                        "shutdown",
                        "/s /t 60 /c \"Family Laptop Manager: Admin yêu cầu tắt máy sau 60 giây. Hãy lưu công việc đang mở!\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, true, "Đã kích hoạt đếm ngược tắt máy 60 giây theo lệnh Admin.", now);

                case RemoteActionType.DefenderQuickScan:
                    Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"Start-MpScan -ScanType QuickScan\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, true, "Đã kích hoạt quét nhanh Microsoft Defender ở chế độ nền.", now);

                case RemoteActionType.CheckWindowsUpdate:
                    Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true });
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, true, "Đã mở mục Windows Update để kiểm tra cập nhật.", now);

                default:
                    return new RemoteActionDecisionDto(
                        action.ActionId, localDeviceId, action.ActionType,
                        true, false, $"Thao tác {action.ActionType} chưa được hỗ trợ thực thi cục bộ.", now);
            }
        }
        catch (Exception ex)
        {
            return new RemoteActionDecisionDto(
                action.ActionId, localDeviceId, action.ActionType,
                true, false, $"Lỗi thực thi: {ex.Message}", now);
        }
    }
}
