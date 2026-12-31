using System.Windows;

namespace FamilyLaptopManager.Admin.Services;

/// <summary>
/// Quản lý chuyển đổi giao diện Crimson Obsidian (Đỏ Đen — mặc định) / Crimson Pearl (Đỏ Trắng) cho ứng dụng Admin.
/// </summary>
public sealed class ThemeService
{
    private const string LightUri = "Resources/LightTheme.xaml";
    private const string DarkUri = "Resources/DarkTheme.xaml";

    // Mặc định mở ở giao diện Đỏ Đen (Crimson Obsidian)
    public bool IsDarkMode { get; private set; } = true;

    public void ApplyTheme(bool darkMode)
    {
        IsDarkMode = darkMode;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var targetUri = new Uri(darkMode ? DarkUri : LightUri, UriKind.Relative);

        var existing = dictionaries.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)));

        var replacement = new ResourceDictionary { Source = targetUri };
        if (existing is not null)
        {
            var index = dictionaries.IndexOf(existing);
            dictionaries[index] = replacement;
        }
        else
        {
            dictionaries.Insert(0, replacement);
        }
    }

    public void ToggleTheme() => ApplyTheme(!IsDarkMode);
}
