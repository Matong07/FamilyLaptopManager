using System.Windows;

namespace FamilyLaptopManager.Client.Views;

/// <summary>
/// Thanh chỉ báo đỏ luôn nổi trên màn hình trong suốt thời gian chia sẻ màn hình hỗ trợ có chấp thuận.
/// Cho phép người dùng Client ngắt phiên ngay lập tức bất kỳ lúc nào.
/// </summary>
public partial class ActiveSupportBannerWindow : Window
{
    private readonly Action _onEndRequested;
    private bool _endInvoked;

    public ActiveSupportBannerWindow(string subject, Action onEndRequested)
    {
        InitializeComponent();
        _onEndRequested = onEndRequested;
        BannerText.Text = $"● ADMIN ĐANG XEM & ĐIỀU KHIỂN MÀN HÌNH: {subject}";

        // Đặt gọn ở mép trên giữa màn hình chính
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 6;

        Closed += (_, _) => TriggerEndOnce();
    }

    private void EndSessionButton_Click(object sender, RoutedEventArgs e)
    {
        TriggerEndOnce();
        Close();
    }

    private void TriggerEndOnce()
    {
        if (_endInvoked) return;
        _endInvoked = true;
        _onEndRequested();
    }
}
