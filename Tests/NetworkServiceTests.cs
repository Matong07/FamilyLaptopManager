using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Serialization;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class NetworkServiceTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _tempDir;

    public NetworkServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "flm-net-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task NetworkServiceFactory_CreatesRadminVpn_AndRejectsFutureModes()
    {
        var vpnDetector = new VpnInterfaceDetector();
        var loggerFactory = NullLoggerFactory.Instance;

        await using var radminService = NetworkServiceFactory.Create(
            Options.Create(new NetworkOptions { TransportMode = NetworkTransportMode.RadminVpnDirect }),
            vpnDetector,
            loggerFactory);

        Assert.IsType<RadminVpnNetworkService>(radminService);
        Assert.Equal(NetworkTransportMode.RadminVpnDirect, radminService.TransportMode);

        Assert.Throws<NotSupportedException>(() =>
            NetworkServiceFactory.Create(
                Options.Create(new NetworkOptions { TransportMode = NetworkTransportMode.WireGuardDirect }),
                vpnDetector,
                loggerFactory));

        Assert.Throws<NotSupportedException>(() =>
            NetworkServiceFactory.Create(
                Options.Create(new NetworkOptions { TransportMode = NetworkTransportMode.RelayServer }),
                vpnDetector,
                loggerFactory));
    }

    [Theory]
    [InlineData("", 5443)]
    [InlineData("26.1.2.3", 0)]
    [InlineData("26.1.2.3", 70000)]
    public async Task TestConnectionAsync_RejectsInvalidEndpoint(string host, int port)
    {
        await using var service = CreateService(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var result = await service.TestConnectionAsync(host, port);

        Assert.False(result.IsReachable);
        Assert.Equal("INVALID_ENDPOINT", result.DiagnosticCode);
    }

    [Fact]
    public async Task TestConnectionAsync_ParsesHealthyServerResponse()
    {
        var health = ApiResponse<HealthCheckResponseDto>.Ok(new HealthCheckResponseDto(
            "FamilyLaptopManager.Server",
            "0.3.0",
            "Healthy",
            NetworkTransportMode.RadminVpnDirect,
            DatabaseReady: true,
            VpnInterfaceDetected: true,
            ServerTimeUtc: DateTimeOffset.UtcNow));

        await using var service = CreateService(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(health, options: JsonOptions)
        }));

        var result = await service.TestConnectionAsync("26.10.0.10", 5443);

        Assert.True(result.IsReachable);
        Assert.True(result.TlsVerified);
        Assert.Equal("OK", result.DiagnosticCode);
        Assert.NotNull(result.LatencyMs);
    }

    [Fact]
    public async Task TestConnectionAsync_ReportsTlsUntrustedDiagnostic()
    {
        await using var service = CreateService(new StubHandler(_ =>
            throw new HttpRequestException("TLS failed", new AuthenticationException("Untrusted cert"))));

        var result = await service.TestConnectionAsync("26.10.0.10", 5443);

        Assert.False(result.IsReachable);
        Assert.False(result.TlsVerified);
        Assert.Equal("TLS_UNTRUSTED", result.DiagnosticCode);
    }

    [Fact]
    public async Task GetAsync_RefreshesJwtOnceAfter401()
    {
        var callCount = 0;
        var lastAuthHeader = string.Empty;

        var handler = new StubHandler(req =>
        {
            if (req.RequestUri?.AbsolutePath == "/api/health")
            {
                var health = ApiResponse<HealthCheckResponseDto>.Ok(new HealthCheckResponseDto(
                    "FamilyLaptopManager.Server", "0.3.0", "Healthy",
                    NetworkTransportMode.RadminVpnDirect, true, true, DateTimeOffset.UtcNow));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(health, options: JsonOptions)
                };
            }

            callCount++;
            lastAuthHeader = req.Headers.Authorization?.ToString() ?? string.Empty;

            if (callCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = JsonContent.Create(ApiResponse<object>.Fail("Expired", "UNAUTHORIZED"), options: JsonOptions)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(ApiResponse<string>.Ok("ok-data"), options: JsonOptions)
            };
        });

        await using var service = CreateService(handler);
        await service.TestConnectionAsync("26.10.0.10", 5443); // thiết lập baseUri
        service.SetAccessToken("expired-jwt");
        service.SetTokenRefreshHandler(_ => Task.FromResult<string?>("fresh-jwt"));

        var response = await service.GetAsync<string>("/api/auth/me");

        Assert.True(response.Success);
        Assert.Equal("ok-data", response.Data);
        Assert.Equal(2, callCount);
        Assert.Equal("Bearer fresh-jwt", lastAuthHeader);
    }

    [Fact]
    public async Task ConnectionConfigStore_SavesLoadsAndClearsProfile()
    {
        var store = new ConnectionConfigStore("admin", _tempDir);
        var profile = new SavedConnectionProfile
        {
            TransportMode = NetworkTransportMode.RadminVpnDirect,
            TargetHost = "26.10.20.30",
            Port = 5443,
            PairedDeviceId = Guid.NewGuid(),
            PairedDeviceName = "ADMIN-WIN11"
        };

        await store.SaveAsync(profile);
        var loaded = await store.LoadAsync();

        Assert.Equal("26.10.20.30", loaded.TargetHost);
        Assert.Equal(5443, loaded.Port);
        Assert.Equal(profile.PairedDeviceId, loaded.PairedDeviceId);

        store.Clear();
        Assert.False(File.Exists(store.FilePath));
    }

    private static RadminVpnNetworkService CreateService(HttpMessageHandler handler) =>
        new(
            Options.Create(new NetworkOptions { RequireHttps = true, ValidateServerCertificate = true }),
            new VpnInterfaceDetector(),
            NullLogger<RadminVpnNetworkService>.Instance,
            new HttpClient(handler));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Hỗ trợ cả handler trả về health response JSON cho TestConnectionAsync
            if (request.RequestUri?.AbsolutePath == "/api/health" && responder.Target is not null)
            {
                try
                {
                    return Task.FromResult(responder(request));
                }
                catch (Exception ex)
                {
                    return Task.FromException<HttpResponseMessage>(ex);
                }
            }

            return Task.FromResult(responder(request));
        }
    }
}
