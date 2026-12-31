using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using FamilyLaptopManager.Admin.ViewModels;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Admin.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private long _lastInlineMouseMoveTicks;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += (_, _) => PlaySectionEnterAnimation();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedItem))
        {
            Dispatcher.BeginInvoke(() =>
            {
                MainContentScrollViewer?.ScrollToTop();
                PlaySectionEnterAnimation();
            });
        }
    }

    private void PlaySectionEnterAnimation()
    {
        if (SectionHostPanel is null || SectionTranslate is null)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var opacityAnim = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(210),
            EasingFunction = ease
        };

        var slideAnim = new DoubleAnimation
        {
            From = 12.0,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(230),
            EasingFunction = ease
        };

        SectionHostPanel.BeginAnimation(OpacityProperty, opacityAnim);
        SectionTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideAnim);
    }

    private bool TryGetInlineNormalizedPoint(MouseEventArgs e, out double normX, out double normY)
    {
        var w = InlineRemoteScreenImage.ActualWidth;
        var h = InlineRemoteScreenImage.ActualHeight;
        if (w <= 1 || h <= 1 || InlineRemoteScreenImage.Source is null)
        {
            normX = 0;
            normY = 0;
            return false;
        }

        var pos = e.GetPosition(InlineRemoteScreenImage);
        normX = Math.Clamp(pos.X / w, 0.0, 1.0);
        normY = Math.Clamp(pos.Y / h, 0.0, 1.0);
        return true;
    }

    private void InlineRemoteScreenImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var now = Environment.TickCount64;
        if (now - _lastInlineMouseMoveTicks < 40) return;
        _lastInlineMouseMoveTicks = now;

        if (TryGetInlineNormalizedPoint(e, out var nx, out var ny))
        {
            _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.MouseMove, nx, ny);
        }
    }

    private void InlineRemoteScreenImage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        InlineRemoteSurface.Focus();
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetInlineNormalizedPoint(e, out var nx, out var ny)) return;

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

    private void InlineRemoteScreenImage_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetInlineNormalizedPoint(e, out var nx, out var ny)) return;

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

    private void InlineRemoteScreenImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        if (!TryGetInlineNormalizedPoint(e, out var nx, out var ny)) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.MouseWheel, nx, ny, wheelDelta: e.Delta);
        e.Handled = true;
    }

    private void InlineRemoteSurface_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk >= 0xFF) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.KeyDown, 0, 0, virtualKeyCode: (ushort)vk);
        e.Handled = true;
    }

    private void InlineRemoteSurface_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_viewModel.RemoteControlInputEnabled || !_viewModel.HasActiveSupportSession) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk >= 0xFF) return;

        _ = _viewModel.SendRemoteInputAsync(RemoteInputEventType.KeyUp, 0, 0, virtualKeyCode: (ushort)vk);
        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnClosed(e);
    }
}
