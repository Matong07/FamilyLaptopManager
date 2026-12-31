using System.Windows;
using FamilyLaptopManager.Client.ViewModels;

namespace FamilyLaptopManager.Client.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
