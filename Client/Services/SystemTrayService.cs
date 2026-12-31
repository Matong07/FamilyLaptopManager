using System.Drawing;
using System.Windows.Forms;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Biểu tượng System Tray minh bạch của Client (không ẩn hoặc ngụy trang ứng dụng).
/// Cho phép người dùng mở lại cửa sổ, xem trạng thái kết nối hoặc thoát hẳn ứng dụng bất kỳ lúc nào.
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon? _ownedAppIcon;
    private bool _disposed;

    public SystemTrayService(Action showWindow, Action refreshNetwork, Action exitApplication)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở Family Laptop Manager", null, (_, _) => showWindow());
        menu.Items.Add("Làm mới kết nối Radmin VPN", null, (_, _) => refreshNetwork());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát hoàn toàn", null, (_, _) => exitApplication());

        _ownedAppIcon = TryLoadAppIcon();

        _notifyIcon = new NotifyIcon
        {
            Text = "Family Laptop Manager — Client",
            Icon = _ownedAppIcon ?? SystemIcons.Shield,
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => showWindow();
    }

    private static Icon? TryLoadAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app-icon.ico", UriKind.Absolute));
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch
        {
            // Dự phòng dùng SystemIcons.Shield nếu không nạp được tài nguyên icon.
        }

        return null;
    }

    public void UpdateStatusTooltip(string statusText)
    {
        if (_disposed)
        {
            return;
        }

        var full = $"Family Laptop Manager — {statusText}";
        // NotifyIcon.Text giới hạn tối đa 63 ký tự trên Windows.
        _notifyIcon.Text = full.Length > 63 ? full[..60] + "..." : full;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.ShowBalloonTip(3500, title, message, icon);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _ownedAppIcon?.Dispose();
    }
}
