using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FamilyLaptopManager.Client.ViewModels;

namespace FamilyLaptopManager.Client.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabControl) || TabContentTranslate is null)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var slide = new DoubleAnimation
        {
            From = 8,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = ease
        };
        var fade = new DoubleAnimation
        {
            From = 0.72,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = ease
        };

        TabContentTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        MainTabControl.BeginAnimation(OpacityProperty, fade);
    }
}
