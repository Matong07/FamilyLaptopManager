using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Interfaces;

namespace FamilyLaptopManager.Shared.Network;

/// <summary>
/// Phát hiện động các giao diện mạng IPv4 trên Windows (ưu tiên Radmin VPN dải 26.0.0.0/8).
/// Không bao giờ giả định IP Radmin VPN cố định.
/// </summary>
public sealed class VpnInterfaceDetector : IVpnInterfaceDetector
{
    public IReadOnlyList<VpnInterfaceInfoDto> GetNetworkInterfaces()
    {
        var results = new List<VpnInterfaceInfoDto>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var ipProps = nic.GetIPProperties();
            foreach (var unicast in ipProps.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                var ipText = unicast.Address.ToString();
                var maskText = unicast.IPv4Mask?.ToString() ?? "255.0.0.0";
                var isRadmin = IsRadminInterface(nic.Name, nic.Description, ipText);

                results.Add(new VpnInterfaceInfoDto(
                    InterfaceName: nic.Name,
                    Description: nic.Description,
                    IpAddress: ipText,
                    SubnetMask: maskText,
                    IsUp: nic.OperationalStatus == OperationalStatus.Up,
                    IsRadminVpn: isRadmin));
            }
        }

        return results
            .OrderByDescending(i => i.IsRadminVpn)
            .ThenByDescending(i => i.IsUp)
            .ThenBy(i => i.InterfaceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public VpnInterfaceInfoDto? DetectPreferredVpnInterface(string preferredName = "Radmin VPN")
    {
        var interfaces = GetNetworkInterfaces();

        // Ưu tiên 1: khớp tên giao diện cấu hình (ví dụ "Radmin VPN") và đang hoạt động
        var byNameUp = interfaces.FirstOrDefault(i =>
            i.IsUp &&
            (i.InterfaceName.Contains(preferredName, StringComparison.OrdinalIgnoreCase) ||
             i.Description.Contains(preferredName, StringComparison.OrdinalIgnoreCase)));
        if (byNameUp is not null)
        {
            return byNameUp;
        }

        // Ưu tiên 2: bất kỳ giao diện nào thuộc dải Radmin VPN 26.0.0.0/8 đang Up
        return interfaces.FirstOrDefault(i => i.IsUp && i.IsRadminVpn);
    }

    public bool IsValidRadminVpnIpv4(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
        {
            return false;
        }

        if (!IPAddress.TryParse(ipAddress.Trim(), out var parsed) ||
            parsed.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = parsed.GetAddressBytes();
        // Radmin VPN cấp địa chỉ IPv4 trong dải 26.0.0.0/8
        return bytes[0] == 26;
    }

    private bool IsRadminInterface(string name, string description, string ipAddress) =>
        name.Contains("Radmin", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("Radmin", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("Famatech", StringComparison.OrdinalIgnoreCase) ||
        IsValidRadminVpnIpv4(ipAddress);
}
