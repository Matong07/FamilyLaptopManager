using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using FamilyLaptopManager.Admin.ViewModels;

namespace FamilyLaptopManager.Admin.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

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

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnClosed(e);
    }
}
