using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace FamilyLaptopManager.Client.Services;

public sealed record ClientThemePreset(
    string Key,
    string DisplayName,
    string AccentHex,
    bool DefaultDarkMode)
{
    public System.Windows.Media.Brush SwatchBrush =>
        new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(AccentHex));
}

public sealed class SavedClientThemeConfig
{
    public string ThemeName { get; set; } = "Xanh Dương";
    public string AccentHex { get; set; } = "#2563EB";
    public bool IsDarkMode { get; set; } = false;
}

/// <summary>
/// Bộ đổi tone màu động cho ứng dụng Client (Windows 10):
/// - Hỗ trợ 8 bảng màu gợi ý + chế độ Sáng/Tối + nhập mã màu Hex tùy ý (#RRGGBB).
/// - Tự động tính bộ màu hài hòa (hover, pressed, soft badge, gradient header, hover bảng) và lưu bền vững trong LocalAppData.
/// </summary>
public sealed class ClientThemeService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _configPath;

    public ClientThemeService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FamilyLaptopManager");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "client_theme.json");
    }

    public IReadOnlyList<ClientThemePreset> Presets { get; } =
    [
        new("OceanBlue",    "Xanh Dương",    "#2563EB", false),
        new("EmeraldMint",  "Xanh Ngọc",     "#059669", false),
        new("RoyalViolet",  "Tím Hiện Đại",  "#7C3AED", false),
        new("SunsetOrange", "Cam Hoàng Hôn", "#EA580C", false),
        new("RosePink",     "Hồng Rose",     "#E11D48", false),
        new("CyanSky",      "Xanh Cyan",     "#0891B2", false),
        new("AmberGold",    "Vàng Hổ Phách", "#D97706", false),
        new("CrimsonDark",  "Đỏ Đen",        "#DC2626", true)
    ];

    public string CurrentThemeName { get; private set; } = "Xanh Dương";
    public string CurrentAccentHex { get; private set; } = "#2563EB";
    public bool IsDarkMode { get; private set; }

    public void ApplySavedTheme()
    {
        var saved = LoadSavedConfig();
        ApplyTheme(saved.AccentHex, saved.IsDarkMode, saved.ThemeName, persist: false);
    }

    public bool TryApplyCustomHex(string? rawHex, bool isDarkMode, out string normalizedHex)
    {
        normalizedHex = NormalizeHex(rawHex);
        if (string.IsNullOrEmpty(normalizedHex))
        {
            return false;
        }

        ApplyTheme(normalizedHex, isDarkMode, $"Tùy chỉnh ({normalizedHex})", persist: true);
        return true;
    }

    public void ApplyPreset(ClientThemePreset preset, bool? overrideDarkMode = null)
    {
        var dark = overrideDarkMode ?? preset.DefaultDarkMode;
        ApplyTheme(preset.AccentHex, dark, preset.DisplayName, persist: true);
    }

    public void ToggleDarkMode()
    {
        ApplyTheme(CurrentAccentHex, !IsDarkMode, CurrentThemeName, persist: true);
    }

    public void ApplyTheme(string accentHex, bool isDarkMode, string? themeName = null, bool persist = true)
    {
        var normalized = NormalizeHex(accentHex);
        if (string.IsNullOrEmpty(normalized))
        {
            normalized = "#2563EB";
        }

        var accent = ParseColor(normalized);
        CurrentAccentHex = normalized;
        IsDarkMode = isDarkMode;
        if (!string.IsNullOrWhiteSpace(themeName))
        {
            CurrentThemeName = themeName;
        }

        var res = System.Windows.Application.Current?.Resources;
        if (res is null)
        {
            return;
        }

        // Bề mặt nền Sáng hoặc Tối hài hòa với màu nhấn người dùng chọn
        var appBg        = isDarkMode ? Blend(Rgb(11, 13, 18), accent, 0.05)  : Blend(Rgb(244, 246, 250), accent, 0.03);
        var cardBg       = isDarkMode ? Blend(Rgb(19, 22, 30), accent, 0.04)  : Rgb(255, 255, 255);
        var cardElevated = isDarkMode ? Blend(Rgb(26, 30, 41), accent, 0.06)  : Blend(Rgb(248, 250, 252), accent, 0.04);
        var inputBg      = isDarkMode ? Rgb(14, 17, 24)                       : Rgb(255, 255, 255);
        var border       = isDarkMode ? Blend(Rgb(43, 49, 64), accent, 0.12)  : Blend(Rgb(226, 232, 240), accent, 0.10);
        var accentBorder = isDarkMode ? Blend(Rgb(35, 35, 45), accent, 0.55)  : Blend(Rgb(255, 255, 255), accent, 0.38);

        var primaryText   = isDarkMode ? Rgb(248, 250, 252) : Rgb(15, 23, 42);
        var secondaryText = isDarkMode ? Rgb(156, 163, 175) : Rgb(71, 85, 105);

        var accentHover    = isDarkMode ? Lighten(accent, 0.18) : Darken(accent, 0.14);
        var accentPressed  = Darken(accent, 0.26);
        var accentSoft     = isDarkMode ? Blend(cardBg, accent, 0.22) : Blend(Rgb(255, 255, 255), accent, 0.10);
        var accentSoftText = isDarkMode ? Lighten(accent, 0.42) : Darken(accent, 0.16);

        var gridHeader   = isDarkMode ? Blend(cardBg, accent, 0.14) : Blend(Rgb(248, 250, 252), accent, 0.08);
        var gridAlt      = isDarkMode ? Blend(cardBg, Rgb(255, 255, 255), 0.03) : Blend(Rgb(248, 250, 252), accent, 0.02);
        var gridHover    = isDarkMode ? Blend(cardBg, accent, 0.20) : Blend(Rgb(255, 255, 255), accent, 0.11);
        var gridSelected = isDarkMode ? Blend(cardBg, accent, 0.34) : Blend(Rgb(255, 255, 255), accent, 0.20);
        var scrollThumb  = isDarkMode ? Blend(Rgb(70, 76, 92), accent, 0.20) : Blend(Rgb(203, 213, 225), accent, 0.16);

        var headerStart = isDarkMode ? Blend(Rgb(16, 18, 26), accent, 0.28) : Blend(Rgb(255, 255, 255), accent, 0.14);
        var headerEnd   = isDarkMode ? Blend(Rgb(15, 17, 24), accent, 0.08) : Rgb(255, 255, 255);

        res["AppBackgroundBrush"]     = MakeFrozenBrush(appBg);
        res["CardBackgroundBrush"]    = MakeFrozenBrush(cardBg);
        res["CardElevatedBrush"]      = MakeFrozenBrush(cardElevated);
        res["InputBackgroundBrush"]   = MakeFrozenBrush(inputBg);
        res["BorderBrushColor"]       = MakeFrozenBrush(border);
        res["AccentBorderBrush"]      = MakeFrozenBrush(accentBorder);
        res["PrimaryTextBrush"]       = MakeFrozenBrush(primaryText);
        res["SecondaryTextBrush"]     = MakeFrozenBrush(secondaryText);
        res["AccentBrush"]            = MakeFrozenBrush(accent);
        res["AccentHoverBrush"]       = MakeFrozenBrush(accentHover);
        res["AccentPressedBrush"]     = MakeFrozenBrush(accentPressed);
        res["AccentSoftBrush"]        = MakeFrozenBrush(accentSoft);
        res["AccentSoftTextBrush"]    = MakeFrozenBrush(accentSoftText);
        res["SuccessBrush"]           = MakeFrozenBrush(isDarkMode ? Rgb(34, 197, 94) : Rgb(22, 163, 74));
        res["WarningBrush"]           = MakeFrozenBrush(isDarkMode ? Rgb(245, 158, 11) : Rgb(217, 119, 6));
        res["DangerSoftBrush"]        = MakeFrozenBrush(isDarkMode ? Rgb(49, 17, 22) : Rgb(254, 242, 242));
        res["DangerBorderBrush"]      = MakeFrozenBrush(isDarkMode ? Rgb(127, 29, 29) : Rgb(254, 202, 202));
        res["DangerTextBrush"]        = MakeFrozenBrush(isDarkMode ? Rgb(252, 165, 165) : Rgb(185, 28, 28));
        res["DataGridHeaderBrush"]    = MakeFrozenBrush(gridHeader);
        res["DataGridRowAltBrush"]    = MakeFrozenBrush(gridAlt);
        res["DataGridHoverBrush"]     = MakeFrozenBrush(gridHover);
        res["DataGridSelectedBrush"]  = MakeFrozenBrush(gridSelected);
        res["ScrollThumbBrush"]       = MakeFrozenBrush(scrollThumb);
        res["ScrollThumbHoverBrush"]  = MakeFrozenBrush(accent);

        var headerGradient = new LinearGradientBrush(headerStart, headerEnd, new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
        headerGradient.Freeze();
        res["HeaderBannerBrush"] = headerGradient;

        var accentGradient = new LinearGradientBrush(accent, Darken(accent, 0.16), new System.Windows.Point(0, 0), new System.Windows.Point(1, 0));
        accentGradient.Freeze();
        res["AccentGradientBrush"] = accentGradient;

        if (persist)
        {
            SaveConfig(new SavedClientThemeConfig
            {
                ThemeName = CurrentThemeName,
                AccentHex = CurrentAccentHex,
                IsDarkMode = IsDarkMode
            });
        }
    }

    private SavedClientThemeConfig LoadSavedConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<SavedClientThemeConfig>(json);
                if (cfg is not null && !string.IsNullOrWhiteSpace(NormalizeHex(cfg.AccentHex)))
                {
                    return cfg;
                }
            }
        }
        catch
        {
            // Dùng mặc định an toàn nếu tệp bị lỗi định dạng.
        }

        return new SavedClientThemeConfig();
    }

    private void SaveConfig(SavedClientThemeConfig cfg)
    {
        try
        {
            File.WriteAllText(_configPath, JsonSerializer.Serialize(cfg, JsonOptions));
        }
        catch
        {
            // Bỏ qua lỗi ghi tệp theme cục bộ để không ảnh hưởng UX.
        }
    }

    public static string NormalizeHex(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var trimmed = input.Trim().TrimStart('#').ToUpperInvariant();
        if (trimmed.Length != 6)
        {
            return string.Empty;
        }

        foreach (var ch in trimmed)
        {
            var isHex = (ch is >= '0' and <= '9') || (ch is >= 'A' and <= 'F');
            if (!isHex)
            {
                return string.Empty;
            }
        }

        return "#" + trimmed;
    }

    private static System.Windows.Media.Color ParseColor(string hex) =>
        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    private static System.Windows.Media.Color Rgb(byte r, byte g, byte b) =>
        System.Windows.Media.Color.FromRgb(r, g, b);

    private static System.Windows.Media.Color Blend(System.Windows.Media.Color a, System.Windows.Media.Color b, double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        return System.Windows.Media.Color.FromRgb(
            (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * ratio), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * ratio), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * ratio), 0, 255));
    }

    private static System.Windows.Media.Color Lighten(System.Windows.Media.Color c, double amount) =>
        Blend(c, Rgb(255, 255, 255), amount);

    private static System.Windows.Media.Color Darken(System.Windows.Media.Color c, double amount) =>
        Blend(c, Rgb(0, 0, 0), amount);

    private static SolidColorBrush MakeFrozenBrush(System.Windows.Media.Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
