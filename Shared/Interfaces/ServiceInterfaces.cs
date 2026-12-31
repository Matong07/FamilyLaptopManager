using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;

namespace FamilyLaptopManager.Shared.Interfaces;

/// <summary>
/// Lớp trừu tượng giao tiếp mạng độc lập (NetworkService).
/// Phiên bản 1 triển khai qua Radmin VPN trực tiếp (Admin → Radmin VPN → Client).
/// Các phiên bản sau có thể thay thế bằng WireGuardNetworkService hoặc RelayServerNetworkService
/// mà không phải viết lại giao diện hay logic nghiệp vụ.
/// </summary>
public interface INetworkService : IAsyncDisposable
{
    /// <summary>
    /// Chế độ giao vận mạng hiện đang sử dụng.
    /// </summary>
    NetworkTransportMode TransportMode { get; }

    /// <summary>
    /// Trạng thái kết nối hiện tại.
    /// </summary>
    ConnectionState CurrentState { get; }

    /// <summary>
    /// Thời điểm kết nối thành công gần nhất (UTC).
    /// </summary>
    DateTimeOffset? LastConnectedAtUtc { get; }

    /// <summary>
    /// Thời điểm nhận heartbeat hợp lệ gần nhất (UTC).
    /// </summary>
    DateTimeOffset? LastHeartbeatAtUtc { get; }

    /// <summary>
    /// Sự kiện thông báo khi trạng thái kết nối thay đổi.
    /// </summary>
    event EventHandler<ConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Thiết lập kết nối tới thiết bị đích (ví dụ: https://&lt;client-radmin-ip&gt;:&lt;port&gt;).
    /// </summary>
    Task ConnectAsync(string targetHost, int port, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ngắt kết nối một cách an toàn.
    /// </summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Kiểm tra khả năng kết nối tới đích qua API /api/health và TLS.
    /// </summary>
    Task<ConnectionDiagnosticResultDto> TestConnectionAsync(
        string targetHost,
        int port,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gửi yêu cầu GET có xác thực và giải mã JSON thành kiểu T.
    /// </summary>
    Task<ApiResponse<T>> GetAsync<T>(string relativePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gửi yêu cầu POST có xác thực với payload và giải mã JSON phản hồi.
    /// </summary>
    Task<ApiResponse<TResponse>> PostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Phát hiện giao diện mạng VPN cục bộ (Radmin VPN / WireGuard) mà không giả định IP cố định.
/// </summary>
public interface IVpnInterfaceDetector
{
    IReadOnlyList<VpnInterfaceInfoDto> GetNetworkInterfaces();
    VpnInterfaceInfoDto? DetectPreferredVpnInterface(string preferredName = "Radmin VPN");
    bool IsValidRadminVpnIpv4(string? ipAddress);
}

/// <summary>
/// Kho lưu trữ bí mật an toàn (triển khai thực tế bằng Windows DPAPI ở Giai đoạn 2).
/// </summary>
public interface ISecretStore
{
    Task SaveSecretAsync(string key, string value, CancellationToken cancellationToken = default);
    Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default);
    Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Ghi nhật ký quản trị vào cơ sở dữ liệu (không ghi bí mật, token, mật khẩu).
/// </summary>
public interface IAuditLogger
{
    Task LogAsync(
        AuditEventType eventType,
        AuditStatus status,
        string actorName,
        string summary,
        Guid? deviceId = null,
        string? details = null,
        string? sourceIp = null,
        CancellationToken cancellationToken = default);
}
