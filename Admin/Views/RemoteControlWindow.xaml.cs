using System.Windows;
using System.Windows.Input;
using FamilyLaptopManager.Admin.ViewModels;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Admin.Views;

public partial class RemoteControlWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private long _lastMouseMoveTicks;

    public RemoteControlWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += (_, _) => RemoteSurfaceHost.Focus();
    }

    private bool TryGetNormalizedPoint(MouseEventArgs e, out double normX, out double normY)
    {
        var w = RemoteScreenImage.ActualWidth;
        var h = RemoteScreenImage.ActualHeight;
        if (w <= 1 || h <= 1 || RemoteScreenImage.Source is null)
        {
            normX = 0;
            normY = 0;
            return false;
        }

        var pos = e.GetPosition(RemoteScreenImage);
        normX = Math.Clamp(pos.X / w, 0.0, 1.0);
        normY = Math.Clamp(pos.Y / h, 0.0, 1.0);
        return true;
    }

    private void RemoteScreenImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var now = Environment.TickCount64;
        if (now - _lastMouseMoveTicks < 35) return; // Tiết lưu mượt ~28 sự kiện/giây tránh nghẽn mạng
        _lastMouseMoveTicks = now;

        if (TryGetNormalizedPoint(e, out var nx, out var ny))
        {
            _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.MouseMove, nx, ny);
        }
    }

    private void RemoteScreenImage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        RemoteSurfaceHost.Focus();
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetNormalizedPoint(e, out var nx, out var ny)) return;

        var evType = e.ChangedButton switch
        {
            MouseButton.Left when e.ClickCount == 2 => RemoteInputEventType.LeftDoubleClick,
            MouseButton.Left => RemoteInputEventType.LeftDown,
            MouseButton.Right => RemoteInputEventType.RightDown,
            MouseButton.Middle => RemoteInputEventType.MiddleDown,
            _ => (RemoteInputEventType?)null
        };

        if (evType.HasValue)
        {
            _ = _viewModel.SendRemoteInputAsync(evType.Value, nx, ny);
            e.Handled = true;
        }
    }

    private void RemoteScreenImage_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetNormalizedPoint(e, out var nx, out var ny)) return;

        var evType = e.ChangedButton switch
        {
            MouseButton.Left => RemoteInputEventType.LeftUp,
            MouseButton.Right => RemoteInputEventType.RightUp,
            MouseButton.Middle => RemoteInputEventType.MiddleUp,
            _ => (RemoteInputEventType?)null
        };

        if (evType.HasValue)
        {
            _ = _viewModel.SendRemoteInputAsync(evType.Value, nx, ny);
            e.Handled = true;
        }
    }

    private void RemoteScreenImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetNormalizedPoint(e, out var nx, out var ny)) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.MouseWheel, nx, ny, wheelDelta: e.Delta);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk >= 0xFF) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.KeyDown, 0, 0, virtualKeyCode: (ushort)vk);
        e.Handled = true;
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk >= 0xFF) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.KeyUp, 0, 0, virtualKeyCode: (ushort)vk);
        e.Handled = true;
    }

    private void EndSessionAndClose_Click(object sender, RoutedEventArgs e)
    {
        _ = _viewModel.EndActiveSupportSessionAsync();
        Close();
    }
}
