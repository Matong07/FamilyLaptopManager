using System.Windows;
using FamilyLaptopManager.Admin.ViewModels;

namespace FamilyLaptopManager.Admin.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
