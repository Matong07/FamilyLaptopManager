using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class VpnInterfaceDetectorTests
{
    private readonly VpnInterfaceDetector _detector = new();

    [Theory]
    [InlineData("26.10.0.10", true)]
    [InlineData("26.0.0.1", true)]
    [InlineData("26.255.255.254", true)]
    [InlineData("192.168.1.10", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("not-an-ip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidRadminVpnIpv4_ValidatesExpectedRange(string? ip, bool expected)
    {
        Assert.Equal(expected, _detector.IsValidRadminVpnIpv4(ip));
    }

    [Fact]
    public void NetworkOptions_BuildBaseUrl_UsesHttpsAndTargetHost()
    {
        var options = new NetworkOptions
        {
            TransportMode = NetworkTransportMode.RadminVpnDirect,
            TargetHost = "26.10.20.30",
            Port = 5443,
            RequireHttps = true
        };

        Assert.Equal("https://26.10.20.30:5443", options.BuildBaseUrl());
    }
}
