using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Logging;
using FamilyLaptopManager.Shared.Security;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Shared.Network;

/// <summary>
/// Triển khai <see cref="INetworkService"/> cho kiến trúc kết nối trực tiếp qua Radmin VPN:
/// Admin Application → Radmin VPN (HTTPS + SignalR) → Client/Server Application.
/// Tuân thủ bảo mật: luôn xác minh chứng thư TLS khi ValidateServerCertificate = true,
/// heartbeat định kỳ và tự kết nối lại khi mạng gián đoạn.
/// </summary>
public sealed class RadminVpnNetworkService : INetworkService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly NetworkOptions _options;
    private readonly IVpnInterfaceDetector _vpnDetector;
    private readonly ILogger<RadminVpnNetworkService> _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly X509Certificate2? _pinnedCaCert;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly List<Action<HubConnection>> _hubRegistrations = [];
    private readonly object _registrationLock = new();

    private HubConnection? _hubConnection;
    private CancellationTokenSource? _heartbeatCts;
    private Task? _heartbeatTask;
    private Uri? _baseUri;
    private string? _accessToken;
    private Func<CancellationToken, Task<string?>>? _tokenRefreshHandler;
    private ConnectionState _currentState = ConnectionState.Disconnected;
    private DateTimeOffset? _lastConnectedAtUtc;
    private DateTimeOffset? _lastHeartbeatAtUtc;
    private bool _disposed;

    public RadminVpnNetworkService(
        IOptions<NetworkOptions> options,
        IVpnInterfaceDetector vpnDetector,
        ILogger<RadminVpnNetworkService> logger,
        HttpClient? httpClient = null)
    {
        _options = options.Value;
        _vpnDetector = vpnDetector;
        _logger = logger;
        _pinnedCaCert = TlsCertificateValidator.TryLoadPublicCertificate(_options.PinnedCaCertificatePath);

        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new HttpClientHandler();
            if (_pinnedCaCert is not null)
            {
                handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                    TlsCertificateValidator.ValidateWithPinnedCa(cert, chain, errors, _pinnedCaCert);
            }

            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 3, 120))
            };
            _ownsHttpClient = true;
        }
    }

    public NetworkTransportMode TransportMode => NetworkTransportMode.RadminVpnDirect;
    public ConnectionState CurrentState => _currentState;
    public DateTimeOffset? LastConnectedAtUtc => _lastConnectedAtUtc;
    public DateTimeOffset? LastHeartbeatAtUtc => _lastHeartbeatAtUtc;
    public Uri? CurrentBaseUri => _baseUri;

    public event EventHandler<ConnectionState>? ConnectionStateChanged;
    public event EventHandler<DateTimeOffset>? HeartbeatSucceeded;

    /// <summary>
    /// Cập nhật JWT access token đang sử dụng cho cả REST API và SignalR.
    /// Không ghi token ra log.
    /// </summary>
    public void SetAccessToken(string? accessToken)
    {
        _accessToken = string.IsNullOrWhiteSpace(accessToken) ? null : accessToken.Trim();
    }

    /// <summary>
    /// Đăng ký hàm tự động cấp lại JWT khi token hết hạn.
    /// </summary>
    public void SetTokenRefreshHandler(Func<CancellationToken, Task<string?>>? handler)
    {
        _tokenRefreshHandler = handler;
    }

    /// <summary>
    /// Đăng ký bộ lắng nghe sự kiện SignalR thời gian thực (tự động gắn lại sau mỗi lần ConnectAsync).
    /// </summary>
    public void RegisterHubHandler<T>(string methodName, Action<T> handler)
    {
        void Bind(HubConnection conn) => conn.On(methodName, handler);

        lock (_registrationLock)
        {
            _hubRegistrations.Add(Bind);
            if (_hubConnection is not null)
            {
                Bind(_hubConnection);
            }
        }
    }

    /// <summary>
    /// Gọi phương thức trên SignalR Hub (ví dụ gửi khung hình hỗ trợ có chấp thuận hoặc báo cáo Screen Time).
    /// </summary>
    public async Task InvokeHubAsync(string methodName, object? arg1, CancellationToken cancellationToken = default)
    {
        if (_hubConnection?.State != HubConnectionState.Connected)
        {
            return;
        }

        await _hubConnection.InvokeAsync(methodName, arg1, cancellationToken);
    }

    /// <summary>
    /// Gọi phương thức trên SignalR Hub và trả về false nếu chưa kết nối (giúp caller chủ động kết nối lại).
    /// </summary>
    public async Task<bool> TryInvokeHubAsync(string methodName, object? arg1, CancellationToken cancellationToken = default)
    {
        if (_hubConnection?.State != HubConnectionState.Connected)
        {
            return false;
        }

        await _hubConnection.InvokeAsync(methodName, arg1, cancellationToken);
        return true;
    }

    /// <summary>
    /// Gửi thông điệp SignalR dạng fire-and-forget (SendAsync) không chờ ACK khứ hồi — giúp stream màn hình &amp; chuột đạt 20+ FPS mượt mà.
    /// </summary>
    public async Task<bool> TrySendHubAsync(string methodName, object? arg1, CancellationToken cancellationToken = default)
    {
        if (_hubConnection?.State != HubConnectionState.Connected)
        {
            return false;
        }

        await _hubConnection.SendAsync(methodName, arg1, cancellationToken);
        return true;
    }

    public async Task ConnectAsync(string targetHost, int port, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var validationError = ValidateEndpoint(targetHost, port);
        if (validationError is not null)
        {
            SetState(ConnectionState.Faulted);
            throw new ArgumentException(validationError, nameof(targetHost));
        }

        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            await DisconnectInternalAsync();

            var scheme = _options.RequireHttps ? "https" : "http";
            _baseUri = new Uri($"{scheme}://{targetHost.Trim()}:{port}");
            SetState(ConnectionState.Connecting);

            var hubUrl = new Uri(_baseUri, "/hubs/family");
            var delays = BuildReconnectDelays();

            _hubConnection = new HubConnectionBuilder()
                .WithUrl(hubUrl, httpOptions =>
                {
                    if (_pinnedCaCert is not null)
                    {
                        httpOptions.HttpMessageHandlerFactory = inner =>
                        {
                            if (inner is HttpClientHandler clientHandler)
                            {
                                clientHandler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                                    TlsCertificateValidator.ValidateWithPinnedCa(cert, chain, errors, _pinnedCaCert);
                            }
                            else if (inner is SocketsHttpHandler socketsHandler)
                            {
                                socketsHandler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                                    TlsCertificateValidator.ValidateWithPinnedCa(cert, chain, errors, _pinnedCaCert);
                            }
                            return inner;
                        };

                        // Bắt buộc cấu hình cho ClientWebSocket trên .NET 8 để nâng cấp WSS dùng đúng Local CA đã ghim!
                        httpOptions.WebSocketConfiguration = wsOptions =>
                        {
                            wsOptions.RemoteCertificateValidationCallback = (_, cert, chain, errors) =>
                                TlsCertificateValidator.ValidateWithPinnedCa(cert, chain, errors, _pinnedCaCert);
                        };
                    }

                    httpOptions.AccessTokenProvider = async () =>
                    {
                        if (!string.IsNullOrWhiteSpace(_accessToken))
                        {
                            return _accessToken;
                        }

                        if (_tokenRefreshHandler is not null)
                        {
                            var refreshed = await _tokenRefreshHandler(CancellationToken.None);
                            if (!string.IsNullOrWhiteSpace(refreshed))
                            {
                                _accessToken = refreshed;
                                return refreshed;
                            }
                        }

                        return null;
                    };
                })
                .WithAutomaticReconnect(new ConfiguredRetryPolicy(delays))
                .AddJsonProtocol(protocol =>
                {
                    protocol.PayloadSerializerOptions.PropertyNameCaseInsensitive = true;
                    protocol.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                })
                .Build();

            lock (_registrationLock)
            {
                foreach (var bind in _hubRegistrations)
                {
                    bind(_hubConnection);
                }
            }

            _hubConnection.Reconnecting += error =>
            {
                _logger.LogWarning("SignalR đang kết nối lại tới {BaseUri}: {Error}",
                    _baseUri, SensitiveDataRedactor.Redact(error?.Message));
                SetState(ConnectionState.Reconnecting);
                return Task.CompletedTask;
            };

            _hubConnection.Reconnected += connectionId =>
            {
                _lastConnectedAtUtc = DateTimeOffset.UtcNow;
                _lastHeartbeatAtUtc = DateTimeOffset.UtcNow;
                _logger.LogInformation("SignalR đã tự kết nối lại thành công (ConnectionId={ConnectionId}).", connectionId);
                SetState(ConnectionState.Connected);
                return Task.CompletedTask;
            };

            _hubConnection.Closed += error =>
            {
                if (error is not null)
                {
                    _logger.LogWarning("SignalR đã đóng kết nối: {Error}", SensitiveDataRedactor.Redact(error.Message));
                    SetState(ConnectionState.Faulted);
                }
                else
                {
                    SetState(ConnectionState.Disconnected);
                }
                return Task.CompletedTask;
            };

            await _hubConnection.StartAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow;
            _lastConnectedAtUtc = now;
            _lastHeartbeatAtUtc = now;
            SetState(ConnectionState.Connected);
            StartHeartbeatLoop();

            _logger.LogInformation("Đã kết nối SignalR tới {BaseUri} qua chế độ {Mode}.", _baseUri, TransportMode);
        }
        catch (Exception ex)
        {
            SetState(ConnectionState.Faulted);
            _logger.LogError("Không thể kết nối SignalR tới {Host}:{Port}: {Error}",
                targetHost, port, SensitiveDataRedactor.Redact(ex.Message));
            throw;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            await DisconnectInternalAsync();
            SetState(ConnectionState.Disconnected);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task<ConnectionDiagnosticResultDto> TestConnectionAsync(
        string targetHost,
        int port,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var host = targetHost?.Trim() ?? string.Empty;

        var validationError = ValidateEndpoint(host, port);
        if (validationError is not null)
        {
            return new ConnectionDiagnosticResultDto(
                false, host, port, TransportMode, null, false, validationError, "INVALID_ENDPOINT", now);
        }

        var scheme = _options.RequireHttps ? "https" : "http";
        var healthUri = new Uri($"{scheme}://{host}:{port}/api/health");
        var sw = Stopwatch.StartNew();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, healthUri);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                return new ConnectionDiagnosticResultDto(
                    false, host, port, TransportMode, sw.ElapsedMilliseconds, _options.RequireHttps,
                    $"Máy đích phản hồi mã HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                    $"HTTP_{(int)response.StatusCode}", now);
            }

            var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<HealthCheckResponseDto>>(
                JsonOptions, cancellationToken);

            if (envelope?.Data is null)
            {
                return new ConnectionDiagnosticResultDto(
                    false, host, port, TransportMode, sw.ElapsedMilliseconds, _options.RequireHttps,
                    "Phản hồi từ /api/health không đúng định dạng Family Laptop Manager.",
                    "INVALID_HEALTH_PAYLOAD", now);
            }

            _baseUri = new Uri($"{scheme}://{host}:{port}");
            var note = envelope.Data.DatabaseReady
                ? $"Kết nối OK ({sw.ElapsedMilliseconds} ms) — Server v{envelope.Data.Version}, DB sẵn sàng."
                : $"Kết nối được ({sw.ElapsedMilliseconds} ms) nhưng cơ sở dữ liệu Server chưa sẵn sàng.";

            return new ConnectionDiagnosticResultDto(
                envelope.Data.DatabaseReady,
                host,
                port,
                TransportMode,
                sw.ElapsedMilliseconds,
                _options.RequireHttps,
                note,
                envelope.Data.DatabaseReady ? "OK" : "DB_DEGRADED",
                now);
        }
        catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
        {
            sw.Stop();
            return new ConnectionDiagnosticResultDto(
                false, host, port, TransportMode, sw.ElapsedMilliseconds, false,
                "Lỗi xác minh chứng thư TLS/HTTPS. Vui lòng tin cậy chứng thư hợp lệ trên máy Admin (không tắt kiểm tra TLS).",
                "TLS_UNTRUSTED", now);
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException sock)
        {
            sw.Stop();
            var (code, message) = sock.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => ("CONNECTION_REFUSED",
                    $"Máy đích từ chối kết nối cổng {port}. Kiểm tra Server đã chạy trên Client chưa."),
                SocketError.TimedOut => ("TIMEOUT",
                    "Hết thời gian chờ. Kiểm tra cả hai máy đã vào cùng mạng Radmin VPN và quy tắc Windows Firewall cổng " + port + "."),
                SocketError.HostNotFound => ("DNS_FAILED",
                    "Không phân giải được địa chỉ máy đích. Hãy dùng địa chỉ IPv4 Radmin VPN (26.x.x.x)."),
                _ => ("NETWORK_ERROR", $"Lỗi mạng ({sock.SocketErrorCode}): {sock.Message}")
            };

            return new ConnectionDiagnosticResultDto(
                false, host, port, TransportMode, sw.ElapsedMilliseconds, false, message, code, now);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ConnectionDiagnosticResultDto(
                false, host, port, TransportMode, sw.ElapsedMilliseconds, false,
                $"Hết thời gian chờ phản hồi từ {host}:{port}. Kiểm tra kết nối Radmin VPN và Windows Firewall.",
                "TIMEOUT", now);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ConnectionDiagnosticResultDto(
                false, host, port, TransportMode, sw.ElapsedMilliseconds, false,
                $"Không thể kết nối: {SensitiveDataRedactor.Redact(ex.Message)}",
                "UNKNOWN_ERROR", now);
        }
    }

    public async Task<ApiResponse<T>> GetAsync<T>(string relativePath, CancellationToken cancellationToken = default)
    {
        return await SendWithAuthAsync<T>(
            HttpMethod.Get,
            relativePath,
            contentFactory: null,
            allowRefresh: true,
            cancellationToken);
    }

    public async Task<ApiResponse<TResponse>> PostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        CancellationToken cancellationToken = default)
    {
        return await SendWithAuthAsync<TResponse>(
            HttpMethod.Post,
            relativePath,
            contentFactory: () => JsonContent.Create(payload, options: JsonOptions),
            allowRefresh: true,
            cancellationToken);
    }

    public async Task<ApiResponse<TResponse>> DeleteAsync<TResponse>(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        return await SendWithAuthAsync<TResponse>(
            HttpMethod.Delete,
            relativePath,
            contentFactory: null,
            allowRefresh: true,
            cancellationToken);
    }

    /// <summary>
    /// Tải tệp (ví dụ gói cập nhật .zip) qua HTTPS có xác thực JWT với thời gian chờ mở rộng cho tệp lớn.
    /// </summary>
    public async Task<ApiResponse<TResponse>> UploadFileMultipartAsync<TResponse>(
        string relativePath,
        string filePath,
        IReadOnlyDictionary<string, string> formFields,
        CancellationToken cancellationToken = default)
    {
        if (_baseUri is null)
        {
            return ApiResponse<TResponse>.Fail(
                "Chưa cấu hình địa chỉ máy đích (IP Radmin VPN và cổng).",
                "ENDPOINT_NOT_CONFIGURED");
        }

        if (!File.Exists(filePath))
        {
            return ApiResponse<TResponse>.Fail("Không tìm thấy tệp gói cập nhật trên máy Admin.", "FILE_NOT_FOUND");
        }

        var targetUri = new Uri(_baseUri, relativePath.StartsWith('/') ? relativePath : "/" + relativePath);

        try
        {
            using var handler = new HttpClientHandler();
            if (_pinnedCaCert is not null)
            {
                handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                    TlsCertificateValidator.ValidateWithPinnedCa(cert, chain, errors, _pinnedCaCert);
            }

            using var uploadClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMinutes(10)
            };

            using var form = new MultipartFormDataContent();
            foreach (var kv in formFields)
            {
                form.Add(new StringContent(kv.Value), kv.Key);
            }

            await using var fileStream = File.OpenRead(filePath);
            var streamContent = new StreamContent(fileStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            form.Add(streamContent, "package", Path.GetFileName(filePath));

            using var request = new HttpRequestMessage(HttpMethod.Post, targetUri) { Content = form };
            if (!string.IsNullOrWhiteSpace(_accessToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            }

            using var response = await uploadClient.SendAsync(request, cancellationToken);
            var parsed = await response.Content.ReadFromJsonAsync<ApiResponse<TResponse>>(JsonOptions, cancellationToken);
            if (parsed is not null)
            {
                return parsed;
            }

            return response.IsSuccessStatusCode
                ? ApiResponse<TResponse>.Fail("Phản hồi rỗng từ máy đích.", "EMPTY_RESPONSE")
                : ApiResponse<TResponse>.Fail($"Tải gói thất bại với mã HTTP {(int)response.StatusCode}.", $"HTTP_{(int)response.StatusCode}");
        }
        catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
        {
            return ApiResponse<TResponse>.Fail(
                "Lỗi xác minh chứng thư TLS/HTTPS khi tải gói cập nhật.",
                "TLS_UNTRUSTED");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lỗi tải gói cập nhật lên {Path}: {Error}", relativePath, SensitiveDataRedactor.Redact(ex.Message));
            return ApiResponse<TResponse>.Fail(
                $"Lỗi tải gói cập nhật: {SensitiveDataRedactor.Redact(ex.Message)}",
                "UPLOAD_ERROR");
        }
    }

    private async Task<ApiResponse<T>> SendWithAuthAsync<T>(
        HttpMethod method,
        string relativePath,
        Func<HttpContent>? contentFactory,
        bool allowRefresh,
        CancellationToken cancellationToken)
    {
        if (_baseUri is null &&
            allowRefresh &&
            _tokenRefreshHandler is not null &&
            !relativePath.Contains("/api/auth/token", StringComparison.OrdinalIgnoreCase))
        {
            var bootstrappedToken = await _tokenRefreshHandler(cancellationToken);
            if (!string.IsNullOrWhiteSpace(bootstrappedToken))
            {
                _accessToken = bootstrappedToken;
            }
        }

        if (_baseUri is null)
        {
            return ApiResponse<T>.Fail(
                "Chưa cấu hình địa chỉ máy đích (IP Radmin VPN và cổng).",
                "ENDPOINT_NOT_CONFIGURED");
        }

        var targetUri = new Uri(_baseUri, relativePath.StartsWith('/') ? relativePath : "/" + relativePath);

        try
        {
            using var request = new HttpRequestMessage(method, targetUri);
            if (contentFactory is not null)
            {
                request.Content = contentFactory();
            }

            if (!string.IsNullOrWhiteSpace(_accessToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            }

            using var response = await _httpClient.SendAsync(request, cancellationToken);

            // Tự động làm mới JWT một lần nếu hết hạn
            if (response.StatusCode == HttpStatusCode.Unauthorized && allowRefresh && _tokenRefreshHandler is not null)
            {
                var refreshed = await _tokenRefreshHandler(cancellationToken);
                if (!string.IsNullOrWhiteSpace(refreshed))
                {
                    _accessToken = refreshed;
                    return await SendWithAuthAsync<T>(method, relativePath, contentFactory, allowRefresh: false, cancellationToken);
                }
            }

            var parsed = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(JsonOptions, cancellationToken);
            if (parsed is not null)
            {
                return parsed;
            }

            return response.IsSuccessStatusCode
                ? ApiResponse<T>.Fail("Phản hồi rỗng từ máy đích.", "EMPTY_RESPONSE")
                : ApiResponse<T>.Fail($"Yêu cầu thất bại với mã HTTP {(int)response.StatusCode}.", $"HTTP_{(int)response.StatusCode}");
        }
        catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
        {
            return ApiResponse<T>.Fail(
                "Lỗi xác minh chứng thư TLS/HTTPS. Không tắt kiểm tra chứng thư.",
                "TLS_UNTRUSTED");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lỗi gửi {Method} {Path}: {Error}", method, relativePath, SensitiveDataRedactor.Redact(ex.Message));
            return ApiResponse<T>.Fail(
                $"Lỗi kết nối tới máy đích: {SensitiveDataRedactor.Redact(ex.Message)}",
                "NETWORK_ERROR");
        }
    }

    private void StartHeartbeatLoop()
    {
        StopHeartbeatLoop();
        var intervalSeconds = Math.Clamp(_options.HeartbeatIntervalSeconds, 5, 300);
        _heartbeatCts = new CancellationTokenSource();
        var token = _heartbeatCts.Token;

        _heartbeatTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    if (_hubConnection?.State == HubConnectionState.Connected)
                    {
                        var localVpn = _vpnDetector.DetectPreferredVpnInterface(_options.PreferredVpnInterfaceName);
                        var serverTime = await _hubConnection.InvokeAsync<DateTimeOffset>(
                            "Heartbeat",
                            localVpn?.IpAddress,
                            token);

                        _lastHeartbeatAtUtc = serverTime;
                        HeartbeatSucceeded?.Invoke(this, serverTime);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Heartbeat thất bại: {Error}", SensitiveDataRedactor.Redact(ex.Message));
                }
            }
        }, token);
    }

    private void StopHeartbeatLoop()
    {
        if (_heartbeatCts is null)
        {
            return;
        }

        try
        {
            _heartbeatCts.Cancel();
        }
        catch
        {
            // Ignore
        }
        finally
        {
            _heartbeatCts.Dispose();
            _heartbeatCts = null;
            _heartbeatTask = null;
        }
    }

    private async Task DisconnectInternalAsync()
    {
        StopHeartbeatLoop();

        if (_hubConnection is not null)
        {
            try
            {
                await _hubConnection.StopAsync();
            }
            catch
            {
                // Ignore stop errors during cleanup.
            }
            finally
            {
                await _hubConnection.DisposeAsync();
                _hubConnection = null;
            }
        }
    }

    private TimeSpan[] BuildReconnectDelays()
    {
        var configured = _options.ReconnectDelaysSeconds;
        if (configured is null || configured.Length == 0)
        {
            return [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
        }

        return configured.Select(s => TimeSpan.FromSeconds(Math.Clamp(s, 1, 120))).ToArray();
    }

    private static string? ValidateEndpoint(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return "Vui lòng nhập địa chỉ IPv4 Radmin VPN của máy đích.";
        }

        if (port < 1 || port > 65535)
        {
            return "Cổng kết nối phải nằm trong khoảng 1–65535.";
        }

        if (!IPAddress.TryParse(host, out _) && Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            return "Địa chỉ máy đích không hợp lệ.";
        }

        return null;
    }

    private void SetState(ConnectionState newState)
    {
        if (_currentState == newState)
        {
            return;
        }

        _currentState = newState;
        ConnectionStateChanged?.Invoke(this, newState);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await DisconnectInternalAsync();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
        _pinnedCaCert?.Dispose();
        _connectLock.Dispose();
    }

    private sealed class ConfiguredRetryPolicy(TimeSpan[] delays) : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            var index = (int)Math.Min(retryContext.PreviousRetryCount, delays.Length - 1);
            return delays[index];
        }
    }
}
