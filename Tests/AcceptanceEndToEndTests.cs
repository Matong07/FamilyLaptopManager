using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FamilyLaptopManager.Tests;

/// <summary>
/// Bộ kiểm thử nghiệm thu End-to-End thực tế:
/// Khởi động tiến trình Server ASP.NET Core thật trên HTTPS (chứng thư SAN cho cả IP Radmin VPN &amp; 127.0.0.1),
/// kiểm chứng toàn bộ: TLS nghiêm ngặt, từ chối thiết bị lạ, ghép nối một lần, phân quyền Admin/Client,
/// mô hình Administrator Authority, phiên hỗ trợ bắt buộc Client chấp thuận, SignalR + Heartbeat,
/// mất kết nối và tự động kết nối lại, thu hồi &amp; khôi phục quyền, và không lộ bí mật trong log.
/// </summary>
public sealed class AcceptanceEndToEndTests : IAsyncLifetime
{
    private readonly string _workDir;
    private readonly string _dbPath;
    private readonly string _logDir;
    private readonly string _caCerPath;
    private readonly string _serverPfxPath;
    private readonly string _certPassword;
    private readonly string _jwtKeyBase64;
    private readonly int _port;
    private readonly string _radminOrLoopbackHost;
    private readonly bool _hasLiveRadminVpn;

    private Process? _serverProcess;

    public AcceptanceEndToEndTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "flm-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);

        _dbPath = Path.Combine(_workDir, "e2e.db");
        _logDir = Path.Combine(_workDir, "logs");
        _caCerPath = Path.Combine(_workDir, "flm-ca.cer");
        _serverPfxPath = Path.Combine(_workDir, "flm-server.pfx");
        _certPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        _jwtKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        _port = GetAvailableTcpPort();

        var detector = new VpnInterfaceDetector();
        var detected = detector.DetectPreferredVpnInterface();
        _hasLiveRadminVpn = detected is not null;
        _radminOrLoopbackHost = detected?.IpAddress ?? "127.0.0.1";
    }

    public async Task InitializeAsync()
    {
        GenerateEphemeralTlsCerts();
        StartServerProcess();
        await WaitForServerHealthyAsync();
    }

    [Fact]
    public async Task FullAcceptanceSuite_HttpsSignalRAuthPoliciesConsentReconnectRevokeAndAudit()
    {
        var vpnDetector = new VpnInterfaceDetector();

        // =========================================================================
        // 1. KIỂM TRA TLS NGHIÊM NGẶT (KHÔNG PIN CA -> PHẢI BÁO TLS_UNTRUSTED)
        // =========================================================================
        await using (var untrustedClient = CreateNetworkService(pinnedCaPath: null, heartbeatSec: 5))
        {
            var untrustedResult = await untrustedClient.TestConnectionAsync(_radminOrLoopbackHost, _port);
            Assert.False(untrustedResult.IsReachable);
            Assert.False(untrustedResult.TlsVerified);
            Assert.Equal("TLS_UNTRUSTED", untrustedResult.DiagnosticCode);
        }

        // =========================================================================
        // 2. KẾT NỐI HTTPS HỢP LỆ QUA IP RADMIN VPN (HOẶC LOOPBACK) VỚI PINNED CA
        // =========================================================================
        await using var loopbackClient = CreateNetworkService(_caCerPath, heartbeatSec: 5);
        await using var adminNetwork = CreateNetworkService(_caCerPath, heartbeatSec: 5);
        await using var clientNetwork = CreateNetworkService(_caCerPath, heartbeatSec: 5);

        var loopbackHealth = await loopbackClient.TestConnectionAsync("127.0.0.1", _port);
        Assert.True(loopbackHealth.IsReachable, loopbackHealth.Summary);
        Assert.True(loopbackHealth.TlsVerified);
        Assert.Equal("OK", loopbackHealth.DiagnosticCode);

        var vpnHealth = await adminNetwork.TestConnectionAsync(_radminOrLoopbackHost, _port);
        Assert.True(vpnHealth.IsReachable, vpnHealth.Summary);
        Assert.True(vpnHealth.TlsVerified);
        Assert.Equal("OK", vpnHealth.DiagnosticCode);

        // =========================================================================
        // 3. THIẾT BỊ LẠ CHƯA GHÉP NỐI BỊ TỪ CHỐI 401/403 (KỂ CẢ CÙNG MẠNG RADMIN VPN)
        // =========================================================================
        var unauthDevices = await adminNetwork.GetAsync<IReadOnlyList<DeviceInfoDto>>("/api/devices");
        Assert.False(unauthDevices.Success);
        Assert.Equal("UNAUTHORIZED", unauthDevices.ErrorCode);

        if (_hasLiveRadminVpn)
        {
            // Từ IP Radmin VPN (không phải loopback) chưa đăng nhập Admin không được tạo mã ghép nối!
            var remoteCreateCode = await adminNetwork.PostAsync<CreatePairingCodeRequestDto, PairingCodeResponseDto>(
                "/api/pairing/code", new CreatePairingCodeRequestDto(DeviceRole.Admin));
            Assert.False(remoteCreateCode.Success);
            Assert.Equal("FORBIDDEN", remoteCreateCode.ErrorCode);
        }

        // =========================================================================
        // 4. GHÉP NỐI ADMIN & CLIENT BẰNG MÃ DÙNG MỘT LẦN (REPLAY BỊ CHẶN)
        // =========================================================================
        var adminCodeResp = await loopbackClient.PostAsync<CreatePairingCodeRequestDto, PairingCodeResponseDto>(
            "/api/pairing/code", new CreatePairingCodeRequestDto(DeviceRole.Admin, "E2E Admin Win11"));
        Assert.True(adminCodeResp.Success, adminCodeResp.Message);
        var adminPairingCode = adminCodeResp.Data!.PairingCode;

        var adminPaired = await adminNetwork.PostAsync<CompletePairingRequestDto, CompletePairingResponseDto>(
            "/api/pairing/complete",
            new CompletePairingRequestDto(
                adminPairingCode, "E2E-ADMIN-WIN11", "admin_owner", "Windows 11", _radminOrLoopbackHost, _port));
        Assert.True(adminPaired.Success, adminPaired.Message);
        Assert.Equal(DeviceRole.Admin, adminPaired.Data!.Role);
        var adminDeviceToken = adminPaired.Data.DeviceToken;
        adminNetwork.SetAccessToken(adminPaired.Data.AccessToken);

        // Replay mã đã dùng phải thất bại
        var replayAttempt = await adminNetwork.PostAsync<CompletePairingRequestDto, CompletePairingResponseDto>(
            "/api/pairing/complete",
            new CompletePairingRequestDto(adminPairingCode, "ROGUE-PC", "hacker", "Win10", "26.9.9.9", _port));
        Assert.False(replayAttempt.Success);

        // Đăng ký thiết bị Client
        var clientCodeResp = await loopbackClient.PostAsync<CreatePairingCodeRequestDto, PairingCodeResponseDto>(
            "/api/pairing/code", new CreatePairingCodeRequestDto(DeviceRole.Client, "E2E Client Win10"));
        Assert.True(clientCodeResp.Success, clientCodeResp.Message);

        await clientNetwork.TestConnectionAsync("127.0.0.1", _port);
        var clientPaired = await clientNetwork.PostAsync<CompletePairingRequestDto, CompletePairingResponseDto>(
            "/api/pairing/complete",
            new CompletePairingRequestDto(
                clientCodeResp.Data!.PairingCode, "E2E-CLIENT-WIN10", "em_hoc_tap", "Windows 10", _radminOrLoopbackHost, _port));
        Assert.True(clientPaired.Success, clientPaired.Message);
        Assert.Equal(DeviceRole.Client, clientPaired.Data!.Role);
        var clientId = clientPaired.Data.DeviceId;
        var clientDeviceToken = clientPaired.Data.DeviceToken;
        clientNetwork.SetAccessToken(clientPaired.Data.AccessToken);

        // =========================================================================
        // 5. ADMIN AUTHORITY + ĐỔI TÊN THIẾT BỊ + TELEMETRY THẬT + BẢO MẬT + PHÂN QUYỀN
        // =========================================================================
        var renameResp = await adminNetwork.PostAsync<RenameDeviceRequestDto, DeviceInfoDto>(
            $"/api/devices/{clientId}/rename",
            new RenameDeviceRequestDto("Laptop Em Minh"));
        Assert.True(renameResp.Success, renameResp.Message);
        Assert.Equal("Laptop Em Minh", renameResp.Data!.DeviceName);

        // Client KHÔNG được tự đổi tên thiết bị -> 403 FORBIDDEN
        var clientTryRename = await clientNetwork.PostAsync<RenameDeviceRequestDto, DeviceInfoDto>(
            $"/api/devices/{clientId}/rename",
            new RenameDeviceRequestDto("TuDoiTen"));
        Assert.False(clientTryRename.Success);
        Assert.Equal("FORBIDDEN", clientTryRename.ErrorCode);

        var telemetry = await adminNetwork.GetAsync<DeviceDashboardSnapshotDto>("/api/telemetry/current");
        Assert.True(telemetry.Success, telemetry.Message);
        Assert.Equal("Laptop Em Minh", telemetry.Data!.DeviceName);
        Assert.True(telemetry.Data.DiskTotalGb > 0);

        var secStatus = await adminNetwork.GetAsync<SecurityStatusDto>("/api/security/status");
        Assert.True(secStatus.Success, secStatus.Message);
        Assert.False(string.IsNullOrWhiteSpace(secStatus.Data!.WindowsFirewallStatus));

        // Admin áp dụng Screen Time & cấu hình Client từ xa ngay lập tức (không cần Client phê duyệt lại)
        var policyResp = await adminNetwork.PostAsync<UpdateScreenTimePolicyRequestDto, ScreenTimePolicyDto>(
            $"/api/policies/screen-time/{clientId}",
            new UpdateScreenTimePolicyRequestDto(true, 120, 15,
            [new DailyScheduleRuleDto(DayOfWeek.Monday, new TimeOnly(19, 0), new TimeOnly(21, 0), "Học bài", true)]));
        Assert.True(policyResp.Success, policyResp.Message);

        var cfgResp = await adminNetwork.PostAsync<UpdateClientRemoteConfigRequestDto, ClientRemoteConfigDto>(
            $"/api/admin/devices/{clientId}/config",
            new UpdateClientRemoteConfigRequestDto(15, 30, AllowOfflinePolicyEnforcement: true, AutoNotifyPolicyChanges: true));
        Assert.True(cfgResp.Success, cfgResp.Message);

        // Client KHÔNG được gọi endpoint quản trị của Admin -> 403 FORBIDDEN
        var clientTryAdminDevices = await clientNetwork.GetAsync<IReadOnlyList<DeviceInfoDto>>("/api/devices");
        Assert.False(clientTryAdminDevices.Success);
        Assert.Equal("FORBIDDEN", clientTryAdminDevices.ErrorCode);

        var clientTryChangePolicy = await clientNetwork.PostAsync<UpdateScreenTimePolicyRequestDto, ScreenTimePolicyDto>(
            $"/api/policies/screen-time/{clientId}",
            new UpdateScreenTimePolicyRequestDto(false, 1440, 1, []));
        Assert.False(clientTryChangePolicy.Success);
        Assert.Equal("FORBIDDEN", clientTryChangePolicy.ErrorCode);

        // Client đọc chính sách của mình & báo cáo kết quả thực thi về Admin -> OK
        var clientReadsPolicy = await clientNetwork.GetAsync<ScreenTimePolicyDto?>($"/api/policies/screen-time/{clientId}");
        Assert.True(clientReadsPolicy.Success);
        Assert.Equal(120, clientReadsPolicy.Data!.DailyLimitMinutes);

        var execReport = await clientNetwork.PostAsync<PolicyExecutionResultDto, PolicyExecutionResultDto>(
            "/api/admin/policies/execution-report",
            new PolicyExecutionResultDto(clientId, PolicyType.ScreenTime, true, "Đã áp dụng giới hạn 120 phút/ngày."));
        Assert.True(execReport.Success);

        // =========================================================================
        // 6. PHIÊN HỖ TRỢ TỪ XA BẮT BUỘC CLIENT CHẤP THUẬN & CÓ THỂ KẾT THÚC NGAY
        // =========================================================================
        var supportReq = await clientNetwork.PostAsync<CreateSupportRequestDto, SupportRequestDto>(
            "/api/support-requests", new CreateSupportRequestDto("Hỗ trợ cài đặt", "Cần hướng dẫn cài thư viện học tập."));
        Assert.True(supportReq.Success);
        var reqId = supportReq.Data!.Id;

        var sessionRequested = await adminNetwork.PostAsync<object, SupportRequestDto>(
            $"/api/support-requests/{reqId}/request-session", new { });
        Assert.True(sessionRequested.Success);
        Assert.Equal(SupportSessionState.WaitingClientConsent, sessionRequested.Data!.SessionState);

        // Admin tự chấp thuận phải bị từ chối!
        var adminSelfConsent = await adminNetwork.PostAsync<SupportSessionConsentDto, SupportRequestDto>(
            $"/api/support-requests/{reqId}/consent", new SupportSessionConsentDto(true));
        Assert.False(adminSelfConsent.Success);
        Assert.Equal("CLIENT_CONSENT_REQUIRED", adminSelfConsent.ErrorCode);

        // Client chấp thuận -> Active, kiểm chứng SignalR chuyển tiếp khung hình & chuột/bàn phím CHỈ khi Active!
        var frameReceivedTcs = new TaskCompletionSource<SupportScreenFrameDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputReceivedTcs = new TaskCompletionSource<RemoteInputCommandDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        adminNetwork.RegisterHubHandler<SupportScreenFrameDto>("SupportFrameReceived", f => frameReceivedTcs.TrySetResult(f));
        clientNetwork.RegisterHubHandler<RemoteInputCommandDto>("RemoteInputReceived", cmd => inputReceivedTcs.TrySetResult(cmd));

        await adminNetwork.ConnectAsync(_radminOrLoopbackHost, _port);
        await clientNetwork.ConnectAsync("127.0.0.1", _port);

        // Admin chủ động mời nhanh qua /admin-invite phải dừng ở WaitingClientConsent (không bao giờ tự Active!)
        var inviteResp = await adminNetwork.PostAsync<AdminInitiateSupportRequestDto, SupportRequestDto>(
            "/api/support-requests/admin-invite",
            new AdminInitiateSupportRequestDto(clientId, "Mời điều khiển UltraViewer", "Cần hỗ trợ thao tác."));
        Assert.True(inviteResp.Success, inviteResp.Message);
        Assert.Equal(SupportSessionState.WaitingClientConsent, inviteResp.Data!.SessionState);

        // TRƯỚC khi chấp thuận (WaitingClientConsent): gửi khung hình VÀ gửi chuột/phím PHẢI bị Server chặn!
        var sampleFrame = new SupportScreenFrameDto(reqId, clientId, 320, 180, Convert.ToBase64String([1, 2, 3, 4]), DateTimeOffset.UtcNow);
        var sampleClick = new RemoteInputCommandDto(reqId, clientId, RemoteInputEventType.LeftDown, 0.42, 0.73);
        await Assert.ThrowsAnyAsync<Exception>(() => clientNetwork.InvokeHubAsync("PublishSupportFrame", sampleFrame));
        await Assert.ThrowsAnyAsync<Exception>(() => adminNetwork.InvokeHubAsync("SendRemoteInput", sampleClick));

        // Client chấp thuận -> Active
        var clientAccept = await clientNetwork.PostAsync<SupportSessionConsentDto, SupportRequestDto>(
            $"/api/support-requests/{reqId}/consent", new SupportSessionConsentDto(true));
        Assert.True(clientAccept.Success);
        Assert.Equal(SupportSessionState.Active, clientAccept.Data!.SessionState);

        // TRONG phiên Active: khung hình truyền tới Admin VÀ lệnh chuột/phím từ Admin truyền tới Client!
        await clientNetwork.InvokeHubAsync("PublishSupportFrame", sampleFrame);
        var receivedFrame = await frameReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(reqId, receivedFrame.SupportRequestId);

        // Client tự gửi lệnh điều khiển phải bị từ chối (chỉ Admin được gửi SendRemoteInput)
        await Assert.ThrowsAnyAsync<Exception>(() => clientNetwork.InvokeHubAsync("SendRemoteInput", sampleClick));

        await adminNetwork.InvokeHubAsync("SendRemoteInput", sampleClick);
        var receivedInput = await inputReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(reqId, receivedInput.SupportRequestId);
        Assert.Equal(RemoteInputEventType.LeftDown, receivedInput.EventType);
        Assert.InRange(receivedInput.NormalizedX, 0.41, 0.43);
        Assert.InRange(receivedInput.NormalizedY, 0.72, 0.74);

        // Client kết thúc -> EndedByClient, gửi khung hình & điều khiển sau khi kết thúc PHẢI bị chặn lại tức thì!
        var clientEnd = await clientNetwork.PostAsync<object, SupportRequestDto>(
            $"/api/support-requests/{reqId}/end-session", new { });
        Assert.True(clientEnd.Success);
        Assert.Equal(SupportSessionState.EndedByClient, clientEnd.Data!.SessionState);

        await Assert.ThrowsAnyAsync<Exception>(() => clientNetwork.InvokeHubAsync("PublishSupportFrame", sampleFrame));
        await Assert.ThrowsAnyAsync<Exception>(() => adminNetwork.InvokeHubAsync("SendRemoteInput", sampleClick));

        await clientNetwork.DisconnectAsync();
        await adminNetwork.DisconnectAsync();

        // =========================================================================
        // 7. SIGNALR THỰC TẾ + HEARTBEAT + MẤT KẾT NỐI & TỰ KẾT NỐI LẠI
        // =========================================================================
        var reconnectingTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartbeatTcs = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);

        adminNetwork.ConnectionStateChanged += (_, state) =>
        {
            if (state == ConnectionState.Reconnecting) reconnectingTcs.TrySetResult(true);
            if (state == ConnectionState.Connected && reconnectingTcs.Task.IsCompleted) reconnectedTcs.TrySetResult(true);
        };
        adminNetwork.HeartbeatSucceeded += (_, serverTime) => heartbeatTcs.TrySetResult(serverTime);

        await adminNetwork.ConnectAsync(_radminOrLoopbackHost, _port);
        Assert.Equal(ConnectionState.Connected, adminNetwork.CurrentState);

        // Chờ nhận ít nhất 1 heartbeat thực từ Server (chu kỳ 5s)
        var hbTime = await heartbeatTcs.Task.WaitAsync(TimeSpan.FromSeconds(12));
        Assert.True((DateTimeOffset.UtcNow - hbTime).TotalSeconds < 30);

        // Mô phỏng mất kết nối: dừng Server thật -> kiểm tra chuyển sang Reconnecting -> bật lại Server -> tự Connected!
        StopServerProcess();
        Assert.True(await reconnectingTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        StartServerProcess();
        await WaitForServerHealthyAsync();
        Assert.True(await reconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(ConnectionState.Connected, adminNetwork.CurrentState);

        await adminNetwork.DisconnectAsync();

        // =========================================================================
        // 8. THU HỒI QUYỀN LẬP TỨC VÔ HIỆU JWT & ADMIN KHÔI PHỤC QUYỀN
        // =========================================================================
        var revokeResp = await adminNetwork.PostAsync<RevokeDeviceRequestDto, DeviceInfoDto>(
            $"/api/devices/{clientId}/revoke", new RevokeDeviceRequestDto("Kiểm thử thu hồi nghiệm thu"));
        Assert.True(revokeResp.Success);

        // JWT đang cầm trên Client phải lập tức bị 401
        var revokedCall = await clientNetwork.GetAsync<ScreenTimePolicyDto?>($"/api/policies/screen-time/{clientId}");
        Assert.False(revokedCall.Success);
        Assert.Equal("UNAUTHORIZED", revokedCall.ErrorCode);

        // Admin khôi phục quyền -> TokenVersion tăng, token cũ vẫn bị chặn, token mới hoạt động
        var restoreResp = await adminNetwork.PostAsync<object, RestoreDeviceResponseDto>(
            $"/api/admin/devices/{clientId}/restore", new { });
        Assert.True(restoreResp.Success);
        Assert.True(restoreResp.Data!.TokenVersion >= 2);

        var oldTokenRefresh = await clientNetwork.PostAsync<TokenRequestDto, TokenResponseDto>(
            "/api/auth/token", new TokenRequestDto(clientId, clientDeviceToken));
        Assert.False(oldTokenRefresh.Success);

        var newTokenRefresh = await clientNetwork.PostAsync<TokenRequestDto, TokenResponseDto>(
            "/api/auth/token", new TokenRequestDto(clientId, restoreResp.Data.NewDeviceToken));
        Assert.True(newTokenRefresh.Success);

        // =========================================================================
        // 9. KIỂM TRA NHẬT KÝ QUẢN TRỊ & KHÔNG RÒ RỈ BÍ MẬT TRONG LOG / DB
        // =========================================================================
        var auditResp = await adminNetwork.GetAsync<IReadOnlyList<AuditLogDto>>("/api/audit-logs?limit=200");
        Assert.True(auditResp.Success);
        Assert.NotEmpty(auditResp.Data!);
        Assert.Contains(auditResp.Data!, l => l.EventType == AuditEventType.AuthorizationDenied);
        Assert.Contains(auditResp.Data!, l => l.EventType == AuditEventType.DevicePaired);
        Assert.Contains(auditResp.Data!, l => l.EventType == AuditEventType.PolicyUpdated);
        Assert.Contains(auditResp.Data!, l => l.EventType == AuditEventType.PolicyApplied);
        Assert.Contains(auditResp.Data!, l => l.EventType == AuditEventType.DeviceUnpaired);

        string[] secretsToNeverLeak = [adminPairingCode, adminDeviceToken, clientDeviceToken, restoreResp.Data.NewDeviceToken];

        foreach (var entry in auditResp.Data!)
        {
            foreach (var secret in secretsToNeverLeak)
            {
                Assert.DoesNotContain(secret, entry.Summary);
                if (entry.Details is not null) Assert.DoesNotContain(secret, entry.Details);
            }
        }

        var logFiles = Directory.GetFiles(_logDir, "server-*.jsonl");
        Assert.NotEmpty(logFiles);
        foreach (var logFile in logFiles)
        {
            var content = await File.ReadAllTextAsync(logFile);
            foreach (var secret in secretsToNeverLeak)
            {
                Assert.DoesNotContain(secret, content);
            }
        }
    }

    private RadminVpnNetworkService CreateNetworkService(string? pinnedCaPath, int heartbeatSec)
    {
        var opts = Options.Create(new NetworkOptions
        {
            TransportMode = NetworkTransportMode.RadminVpnDirect,
            RequireHttps = true,
            ValidateServerCertificate = true,
            PinnedCaCertificatePath = pinnedCaPath,
            RequestTimeoutSeconds = 10,
            HeartbeatIntervalSeconds = heartbeatSec,
            ReconnectDelaysSeconds = [1, 2, 3, 5]
        });

        return new RadminVpnNetworkService(opts, new VpnInterfaceDetector(), NullLogger<RadminVpnNetworkService>.Instance);
    }

    private void StartServerProcess()
    {
        var serverDll = typeof(Program).Assembly.Location;
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{serverDll}\"",
            WorkingDirectory = Path.GetDirectoryName(serverDll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["Network__Port"] = _port.ToString();
        psi.Environment["Network__TargetHost"] = _radminOrLoopbackHost;
        psi.Environment["Network__RequireHttps"] = "true";
        psi.Environment["Storage__DatabasePath"] = _dbPath;
        psi.Environment["Storage__LogDirectory"] = _logDir;
        psi.Environment["Security__TlsCertificatePath"] = _serverPfxPath;
        psi.Environment["FLM_TLS_CERT_PASSWORD"] = _certPassword;
        psi.Environment["FLM_JWT_SIGNING_KEY"] = _jwtKeyBase64;

        _serverProcess = Process.Start(psi) ?? throw new InvalidOperationException("Không thể khởi động Server E2E.");
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();
    }

    private void StopServerProcess()
    {
        if (_serverProcess is null) return;
        try
        {
            if (!_serverProcess.HasExited)
            {
                _serverProcess.Kill(entireProcessTree: true);
                _serverProcess.WaitForExit(5000);
            }
        }
        finally
        {
            _serverProcess.Dispose();
            _serverProcess = null;
        }
    }

    private async Task WaitForServerHealthyAsync()
    {
        await using var probe = CreateNetworkService(_caCerPath, heartbeatSec: 30);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        ConnectionDiagnosticResultDto? last = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (_serverProcess is { HasExited: true })
            {
                throw new InvalidOperationException($"Server thoát sớm với mã {_serverProcess.ExitCode}.");
            }

            last = await probe.TestConnectionAsync("127.0.0.1", _port);
            if (last.IsReachable)
            {
                return;
            }

            await Task.Delay(300);
        }

        throw new TimeoutException($"Server không sẵn sàng sau 20s: {last?.DiagnosticCode} - {last?.Summary}");
    }

    private void GenerateEphemeralTlsCerts()
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest(
            "CN=FLM E2E Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));

        var now = DateTimeOffset.UtcNow;
        using var caCert = caReq.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
        File.WriteAllBytes(_caCerPath, caCert.Export(X509ContentType.Cert));

        using var srvKey = RSA.Create(2048);
        var srvReq = new CertificateRequest(
            $"CN={_radminOrLoopbackHost}", srvKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        srvReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        srvReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        srvReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Parse(_radminOrLoopbackHost));
        if (_radminOrLoopbackHost != "127.0.0.1")
        {
            san.AddIpAddress(IPAddress.Loopback);
        }
        san.AddDnsName("localhost");
        srvReq.CertificateExtensions.Add(san.Build());

        var serial = RandomNumberGenerator.GetBytes(16);
        using var srvPublic = srvReq.Create(caCert, now.AddMinutes(-5), now.AddDays(1), serial);
        using var srvWithKey = srvPublic.CopyWithPrivateKey(srvKey);
        File.WriteAllBytes(_serverPfxPath, srvWithKey.Export(X509ContentType.Pfx, _certPassword));
    }

    private static int GetAvailableTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public Task DisposeAsync()
    {
        StopServerProcess();
        try
        {
            if (Directory.Exists(_workDir))
            {
                Directory.Delete(_workDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient file lock cleanup
        }
        return Task.CompletedTask;
    }
}
