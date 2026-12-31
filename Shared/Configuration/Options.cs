using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.Configuration;

/// <summary>
/// Cấu hình mạng cho kiến trúc kết nối trực tiếp qua Radmin VPN (hoặc WireGuard / Relay trong tương lai).
/// Không hard-code IP, cổng, token hay thông tin bí mật trong mã nguồn.
/// </summary>
public sealed class NetworkOptions
{
    public const string SectionName = "Network";

    /// <summary>
    /// Chế độ giao vận mạng hiện tại. Mặc định dùng Radmin VPN trực tiếp.
    /// </summary>
    public NetworkTransportMode TransportMode { get; set; } = NetworkTransportMode.RadminVpnDirect;

    /// <summary>
    /// Địa chỉ IPv4 Radmin VPN của máy đích (trên Admin là IP của Client; trên Client/Server là IP bind).
    /// Để trống khi chưa cấu hình hoặc tự phát hiện interface Radmin VPN.
    /// </summary>
    public string TargetHost { get; set; } = string.Empty;

    /// <summary>
    /// Cổng dịch vụ HTTPS/SignalR dùng trong mạng riêng ảo.
    /// </summary>
    public int Port { get; set; } = 5443;

    /// <summary>
    /// Cho phép chỉ bind vào địa chỉ IPv4 thuộc interface Radmin VPN để không lộ cổng ra Internet/LAN khác.
    /// </summary>
    public bool RestrictBindToVpnInterface { get; set; } = true;

    /// <summary>
    /// Tên giao diện mạng VPN ưu tiên (khớp một phần tên interface, ví dụ: "Radmin VPN").
    /// </summary>
    public string PreferredVpnInterfaceName { get; set; } = "Radmin VPN";

    /// <summary>
    /// Cho phép fallback sang 127.0.0.1 chỉ trong môi trường Development để kiểm thử cục bộ.
    /// </summary>
    public bool AllowLoopbackInDevelopment { get; set; } = true;

    /// <summary>
    /// Bắt buộc sử dụng HTTPS/TLS cho mọi kết nối API và SignalR.
    /// </summary>
    public bool RequireHttps { get; set; } = true;

    /// <summary>
    /// Luôn kiểm tra chứng thư TLS theo mặc định (không tắt kiểm tra chứng thư để né lỗi).
    /// </summary>
    public bool ValidateServerCertificate { get; set; } = true;

    /// <summary>
    /// Đường dẫn tệp chứng thư CA công khai (.cer) để xác minh chuỗi tin cậy nội bộ (CustomRootTrust)
    /// cho mạng Radmin VPN mà không cần tắt kiểm tra TLS hay cài vào kho Root hệ thống.
    /// </summary>
    public string? PinnedCaCertificatePath { get; set; }

    /// <summary>
    /// Thời gian chờ mỗi yêu cầu HTTP (giây).
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// Chu kỳ gửi heartbeat kiểm tra trạng thái kết nối (giây).
    /// </summary>
    public int HeartbeatIntervalSeconds { get; set; } = 15;

    /// <summary>
    /// Danh sách độ trễ tự kết nối lại khi mạng gián đoạn (giây).
    /// </summary>
    public int[] ReconnectDelaysSeconds { get; set; } = [2, 5, 10, 20, 30];

    /// <summary>
    /// Danh sách IP Radmin VPN được phép truy cập vào Server (defense-in-depth bổ sung cho xác thực token).
    /// </summary>
    public string[] AllowedPeerAddresses { get; set; } = [];

    /// <summary>
    /// URL cơ sở được tạo từ cấu hình hiện tại (không bao gồm thông tin bí mật).
    /// </summary>
    public string BuildBaseUrl()
    {
        var scheme = RequireHttps ? "https" : "http";
        var host = string.IsNullOrWhiteSpace(TargetHost) ? "127.0.0.1" : TargetHost.Trim();
        return $"{scheme}://{host}:{Port}";
    }
}

/// <summary>
/// Cấu hình bảo mật và lưu trữ dữ liệu; tuyệt đối không chứa mật khẩu hay khóa ký mặc định.
/// </summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>
    /// Tên Issuer cho xác thực token thiết bị.
    /// </summary>
    public string TokenIssuer { get; set; } = "FamilyLaptopManager";

    /// <summary>
    /// Tên Audience cho xác thực token thiết bị.
    /// </summary>
    public string TokenAudience { get; set; } = "FamilyLaptopManager.Devices";

    /// <summary>
    /// Thời hạn hiệu lực mặc định của access token (phút).
    /// </summary>
    public int AccessTokenLifetimeMinutes { get; set; } = 60;

    /// <summary>
    /// Thời gian hiệu lực của mã ghép nối dùng một lần (giây).
    /// </summary>
    public int PairingCodeLifetimeSeconds { get; set; } = 180;

    /// <summary>
    /// Số ngày giữ nhật ký quản trị trước khi dọn theo chính sách lưu trữ (mục 7).
    /// </summary>
    public int AuditLogRetentionDays { get; set; } = 90;

    /// <summary>
    /// Đường dẫn chứng thư TLS (.pfx) khi chạy Server HTTPS qua Radmin VPN.
    /// Có thể cấu hình qua biến môi trường hoặc kho bảo mật DPAPI.
    /// </summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>
    /// Tên biến môi trường chứa mật khẩu chứng thư TLS (không lưu trực tiếp mật khẩu trong appsettings).
    /// </summary>
    public string TlsCertificatePasswordEnvVar { get; set; } = "FLM_TLS_CERT_PASSWORD";
}

/// <summary>
/// Cấu hình lưu trữ SQLite và ghi nhật ký có cấu trúc.
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Đường dẫn tệp cơ sở dữ liệu SQLite. Nếu tương đối sẽ tính theo BaseDirectory.
    /// </summary>
    public string DatabasePath { get; set; } = "data/family_laptop_manager.db";

    /// <summary>
    /// Thư mục ghi nhật ký ứng dụng (JSON Lines).
    /// </summary>
    public string LogDirectory { get; set; } = "logs";

    /// <summary>
    /// Kích thước tối đa mỗi tệp log trước khi xoay vòng (MB).
    /// </summary>
    public int MaxLogFileSizeMb { get; set; } = 10;

    /// <summary>
    /// Số tệp log tối đa được giữ lại.
    /// </summary>
    public int RetainedLogFileCount { get; set; } = 14;
}
