using System.Text.RegularExpressions;

namespace FamilyLaptopManager.Shared.Policies;

public sealed record WebSafetyEvaluation(bool IsFlagged, string? Reason);

/// <summary>
/// Bộ phân loại tên miền an toàn &amp; phát hiện trang cờ bạc / cá độ / tài xỉu ("web đỏ đen").
/// - Minh bạch, chỉ kiểm tra tên miền &amp; tiêu đề công khai, tự động cắt bỏ query string / token nhạy cảm.
/// - Thiết kế tránh báo nhầm các trang bình thường (như alphabet.com, bethesda.net, betterhelp.com).
/// </summary>
public static partial class WebSafetyClassifier
{
    private static readonly HashSet<string> SafeAllowlistedDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "google.com", "google.com.vn", "youtube.com", "gmail.com", "github.com",
        "microsoft.com", "live.com", "office.com", "bing.com", "wikipedia.org",
        "alphabet.com", "bethesda.net", "betterhelp.com", "vnexpress.net", "tuoitre.vn",
        "thanhnien.vn", "dantri.com.vn", "zalo.me", "facebook.com", "messenger.com",
        "stackoverflow.com", "chatgpt.com", "openai.com", "gemini.google.com"
    };

    // Các thương hiệu / gốc tên miền phổ biến của web cờ bạc, cá độ bóng đá, tài xỉu, nổ hũ, lô đề
    private static readonly string[] GamblingDomainStems =
    [
        "kubet", "thabet", "sunwin", "go88", "hitclub", "rikvip", "789club", "789bet",
        "f8bet", "jun88", "hi88", "shbet", "new88", "b52club", "iwin", "twin68", "manclub",
        "w88", "fun88", "188bet", "fb88", "m88", "bong88", "sbobet", "sv388", "dafabet",
        "vn88", "tk88", "qh88", "sodo66", "king88", "mb66", "okvip", "tx88", "ae888",
        "bk8", "1xbet", "bet365", "bet88", "bet168", "bet69", "ggbet", "stake", "bcgame",
        "taixiu", "nohu", "xocdia", "baccarat", "slotgame", "nhacai", "cadobongda",
        "lode88", "lodeonline", "soicau", "keonhacai", "tylekeo", "bongdalu", "casino",
        "pokerstars", "888poker", "daga", "dagathomo", "bj88", "ee88", "uu88", "rr88", "qq88"
    ];

    // Từ khóa tiêu đề rõ ràng liên quan đến cờ bạc / tài xỉu / cá độ
    private static readonly string[] GamblingTitlePhrases =
    [
        "tài xỉu", "tai xiu", "nổ hũ", "no hu", "xóc đĩa", "xoc dia",
        "nhà cái", "nha cai", "cá cược", "ca cuoc", "cá độ bóng đá", "ca do bong da",
        "lô đề online", "lo de online", "game bài đổi thưởng", "game bai doi thuong",
        "casino trực tuyến", "casino truc tuyen", "soi cầu lô", "kèo nhà cái",
        "đá gà trực tiếp", "slot đổi thưởng"
    ];

    [GeneratedRegex(@"(^|[^a-z])(bet\d{2,4}|\d{2,4}bet|vip\d{2,3}bet|win\d{2,3}|club\d{2,3})($|[^a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BettingNumberPattern();

    public static string ExtractDomain(string? rawUrlOrDomain)
    {
        if (string.IsNullOrWhiteSpace(rawUrlOrDomain))
        {
            return string.Empty;
        }

        var trimmed = rawUrlOrDomain.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return NormalizeDomain(uri.Host);
        }

        if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var fallbackUri) && !string.IsNullOrWhiteSpace(fallbackUri.Host))
        {
            return NormalizeDomain(fallbackUri.Host);
        }

        return NormalizeDomain(trimmed);
    }

    public static string NormalizeDomain(string domain)
    {
        var d = domain.Trim().ToLowerInvariant().TrimEnd('.');
        if (d.StartsWith("www.", StringComparison.Ordinal))
        {
            d = d[4..];
        }
        return d;
    }

    /// <summary>
    /// Loại bỏ hoàn toàn ?query và #fragment để không bao giờ lưu token đăng nhập hay tham số cá nhân.
    /// </summary>
    public static string SanitizeUrlForPrivacy(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return string.Empty;
        }

        if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            var path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
            if (path.Length > 120)
            {
                path = path[..120] + "...";
            }
            return $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}{path}";
        }

        var dom = ExtractDomain(rawUrl);
        return string.IsNullOrEmpty(dom) ? string.Empty : $"https://{dom}/";
    }

    public static WebSafetyEvaluation Evaluate(
        string? domainOrUrl,
        string? pageTitle = null,
        bool gamblingDetectionEnabled = true,
        IEnumerable<string>? customBlockedDomains = null,
        IEnumerable<string>? customKeywords = null)
    {
        var domain = ExtractDomain(domainOrUrl);
        if (string.IsNullOrWhiteSpace(domain))
        {
            return new WebSafetyEvaluation(false, null);
        }

        // 1. Kiểm tra danh sách tên miền chặn/theo dõi tùy chỉnh của Admin trước tiên
        if (customBlockedDomains is not null)
        {
            foreach (var rawRule in customBlockedDomains)
            {
                var rule = NormalizeDomain(rawRule);
                if (string.IsNullOrWhiteSpace(rule)) continue;
                if (domain.Equals(rule, StringComparison.OrdinalIgnoreCase) ||
                    domain.EndsWith("." + rule, StringComparison.OrdinalIgnoreCase))
                {
                    return new WebSafetyEvaluation(true, $"Tên miền trong danh sách hạn chế của Admin ({rule})");
                }
            }
        }

        // 2. Kiểm tra từ khóa tùy chỉnh của Admin trên tên miền hoặc tiêu đề
        var titleLower = (pageTitle ?? string.Empty).Trim().ToLowerInvariant();
        if (customKeywords is not null)
        {
            foreach (var rawKw in customKeywords)
            {
                var kw = rawKw.Trim().ToLowerInvariant();
                if (kw.Length < 2) continue;
                if (domain.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(titleLower) && titleLower.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                {
                    return new WebSafetyEvaluation(true, $"Khớp từ khóa cảnh báo của Admin ('{kw}')");
                }
            }
        }

        if (!gamblingDetectionEnabled)
        {
            return new WebSafetyEvaluation(false, null);
        }

        // Bỏ qua các tên miền phổ thông an toàn đã xác minh để tránh báo nhầm
        if (IsAllowlisted(domain))
        {
            return new WebSafetyEvaluation(false, null);
        }

        // 3. Đối chiếu gốc tên miền cờ bạc / cá độ / tài xỉu phổ biến
        var labels = domain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        foreach (var label in labels)
        {
            foreach (var stem in GamblingDomainStems)
            {
                if (label.Contains(stem, StringComparison.OrdinalIgnoreCase))
                {
                    return new WebSafetyEvaluation(true, $"Nghi ngờ web đỏ đen / cờ bạc (tên miền khớp '{stem}')");
                }
            }

            if (BettingNumberPattern().IsMatch(label))
            {
                return new WebSafetyEvaluation(true, $"Nghi ngờ trang cá cược / đổi thưởng (mẫu tên miền '{label}')");
            }
        }

        // 4. Đối chiếu cụm từ cờ bạc rõ ràng trong tiêu đề trang
        if (!string.IsNullOrEmpty(titleLower))
        {
            foreach (var phrase in GamblingTitlePhrases)
            {
                if (titleLower.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                {
                    return new WebSafetyEvaluation(true, $"Nghi ngờ web đỏ đen / cờ bạc (tiêu đề khớp '{phrase}')");
                }
            }
        }

        return new WebSafetyEvaluation(false, null);
    }

    private static bool IsAllowlisted(string domain)
    {
        foreach (var safe in SafeAllowlistedDomains)
        {
            if (domain.Equals(safe, StringComparison.OrdinalIgnoreCase) ||
                domain.EndsWith("." + safe, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
