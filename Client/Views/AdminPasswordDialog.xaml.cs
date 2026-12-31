using System.Windows;

namespace FamilyLaptopManager.Client.Views;

/// <summary>
/// Hộp thoại yêu cầu mật khẩu quản trị (Admin) trước khi cho phép thoát ứng dụng Client,
/// tắt tự khởi động hoặc ngắt ghép nối cục bộ.
/// </summary>
public partial class AdminPasswordDialog : Window
{
    public AdminPasswordDialog(string actionDescription)
    {
        InitializeComponent();
        PromptText.Text = $"Thao tác '{actionDescription}' được bảo vệ. Vui lòng nhập mật khẩu do Admin thiết lập:";
        Loaded += (_, _) => PasswordInput.Focus();
    }

    public string EnteredPassword => PasswordInput.Password;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
