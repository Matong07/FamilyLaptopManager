using System.Windows;

namespace FamilyLaptopManager.Client.Views;

public partial class SupportConsentDialog : Window
{
    public bool Accepted { get; private set; }

    public SupportConsentDialog(string subject, string description)
    {
        InitializeComponent();
        SubjectText.Text = string.IsNullOrWhiteSpace(subject) ? "Hỗ trợ & điều khiển từ xa" : subject;
        DescriptionText.Text = string.IsNullOrWhiteSpace(description)
            ? "Admin muốn xem màn hình và hỗ trợ thao tác trực tiếp trên máy tính này."
            : description;
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        DialogResult = true;
        Close();
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        Accepted = false;
        DialogResult = false;
        Close();
    }
}
