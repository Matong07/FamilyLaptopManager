using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Shared.Network;

/// <summary>
/// Tạo triển khai <see cref="INetworkService"/> tương ứng với chế độ giao vận cấu hình.
/// Khi mở rộng sang WireGuard hoặc Relay Server ở phiên bản sau, chỉ cần thêm lớp tương ứng tại đây.
/// </summary>
public static class NetworkServiceFactory
{
    public static INetworkService Create(
        IOptions<NetworkOptions> options,
        IVpnInterfaceDetector vpnDetector,
        ILoggerFactory loggerFactory,
        HttpClient? httpClient = null)
    {
        return options.Value.TransportMode switch
        {
            NetworkTransportMode.RadminVpnDirect => new RadminVpnNetworkService(
                options,
                vpnDetector,
                loggerFactory.CreateLogger<RadminVpnNetworkService>(),
                httpClient),
            NetworkTransportMode.WireGuardDirect => throw new NotSupportedException(
                "Chế độ WireGuardDirect chưa được triển khai trong phiên bản 1 (Radmin VPN)."),
            NetworkTransportMode.RelayServer => throw new NotSupportedException(
                "Chế độ RelayServer chưa được triển khai trong phiên bản 1 (Radmin VPN)."),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Value.TransportMode,
                "Chế độ giao vận mạng không hợp lệ.")
        };
    }
}
