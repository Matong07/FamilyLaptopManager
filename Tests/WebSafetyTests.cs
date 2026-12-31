using System.Security.Claims;
using FamilyLaptopManager.Server.Controllers;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Policies;
using FamilyLaptopManager.Shared.Reporting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class WebSafetyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientId = Guid.NewGuid();
    private readonly WebTestHubContext _hubContext = new();

    public WebSafetyTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<FamilyManagerDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FamilyManagerDbContext(options);
        _dbContext.Database.EnsureCreated();

        _dbContext.PairedDevices.Add(new PairedDevice
        {
            Id = _clientId,
            DeviceName = "CLIENT-WIN10",
            Role = DeviceRole.Client,
            IsPaired = true
        });
        _dbContext.SaveChanges();
    }

    [Theory]
    [InlineData("https://kubet88.com/login?token=secret", null, true)]
    [InlineData("sunwin.vin", null, true)]
    [InlineData("go88.tv", null, true)]
    [InlineData("https://f8bet.com/game", null, true)]
    [InlineData("https://random-site.xyz", "Game bài đổi thưởng tài xỉu uy tín", true)]
    [InlineData("https://google.com/search?q=hoc+toan", "Google", false)]
    [InlineData("https://alphabet.com", "Alphabet Investor Relations", false)]
    [InlineData("https://bethesda.net/en/dashboard", "Bethesda.net", false)]
    [InlineData("https://vnexpress.net", "VnExpress - Tin tức mới nhất", false)]
    public void Classifier_DetectsGamblingSitesWithoutFalsePositives(string url, string? title, bool expectedFlagged)
    {
        var eval = WebSafetyClassifier.Evaluate(url, title, gamblingDetectionEnabled: true);
        Assert.Equal(expectedFlagged, eval.IsFlagged);
    }

    [Fact]
    public void SanitizeUrlForPrivacy_StripsQueryAndFragmentTokens()
    {
        var sanitized = WebSafetyClassifier.SanitizeUrlForPrivacy(
            "https://example.com/auth/callback?access_token=abc123secret&user=test#private");

        Assert.Equal("https://example.com/auth/callback", sanitized);
        Assert.DoesNotContain("access_token", sanitized);
        Assert.DoesNotContain("private", sanitized);
    }

    [Fact]
    public void Classifier_RespectsAdminCustomDomainsAndKeywords()
    {
        var byDomain = WebSafetyClassifier.Evaluate(
            "https://sub.custom-blocked.example/play",
            gamblingDetectionEnabled: false,
            customBlockedDomains: ["custom-blocked.example"]);
        Assert.True(byDomain.IsFlagged);

        var byKeyword = WebSafetyClassifier.Evaluate(
            "https://normal-host.example",
            pageTitle: "Kèo đặc biệt riêng",
            gamblingDetectionEnabled: false,
            customKeywords: ["kèo đặc biệt"]);
        Assert.True(byKeyword.IsFlagged);
    }

    [Fact]
    public async Task WebSafetyController_RecordsHistoryFlagsGamblingAndFiltersDnsNoise()
    {
        var adminCtrl = CreateController(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11");
        var clientCtrl = CreateController(_clientId, DeviceRole.Client, "CLIENT-WIN10");

        // 1. Admin thiết lập chính sách An toàn Web + thêm tên miền chặn tùy chỉnh
        var policyRes = await adminCtrl.UpdatePolicy(
            _clientId,
            new UpdateWebSafetyPolicyRequestDto(
                MonitoringEnabled: true,
                GamblingDetectionEnabled: true,
                DnsCacheCheckEnabled: true,
                BlockWithHostsEnabled: false,
                CustomBlockedDomains: ["my-blocked-bet.test"],
                CustomKeywords: ["napthe88"]),
            CancellationToken.None);
        var policyOk = Assert.IsType<OkObjectResult>(policyRes.Result);
        var policyDto = Assert.IsType<ApiResponse<WebSafetyPolicyDto>>(policyOk.Value).Data!;
        Assert.Contains("my-blocked-bet.test", policyDto.CustomBlockedDomains);

        // 2. Client gửi batch gồm: 1 trang học tập bình thường, 1 trang cờ bạc (browser), 1 DNS Cache sạch (phải bỏ qua), 1 DNS Cache cờ bạc (phải gắn cờ!)
        var now = DateTimeOffset.UtcNow;
        var batch = new ReportWebVisitsBatchRequestDto(_clientId,
        [
            new WebVisitItemInputDto("Google Chrome", "youtube.com", "https://youtube.com/watch?v=secret123", "Học toán lớp 10", 3, now.AddMinutes(-10), "BrowserHistory"),
            new WebVisitItemInputDto("Google Chrome", "kubet88.com", "https://kubet88.com/?ref=xyz", "Trang chủ Kubet", 1, now.AddMinutes(-5), "BrowserHistory"),
            new WebVisitItemInputDto("DNS Cache (Ẩn danh / Hệ thống)", "microsoft.com", "https://microsoft.com/", "Clean DNS", 1, now.AddMinutes(-2), "DnsCache"),
            new WebVisitItemInputDto("DNS Cache (Ẩn danh / Hệ thống)", "sunwin.vin", "https://sunwin.vin/", "Phát hiện DNS Cache", 1, now.AddMinutes(-1), "DnsCache")
        ]);

        var reportRes = await clientCtrl.ReportVisits(batch, CancellationToken.None);
        var reportOk = Assert.IsType<OkObjectResult>(reportRes.Result);
        Assert.Equal(3, ((ApiResponse<int>)reportOk.Value!).Data); // microsoft.com DNS Cache sạch bị loại bỏ!

        // 3. Admin xem báo cáo tổng hợp: đúng 2 cảnh báo đỏ đen (kubet88 + sunwin từ DNS Cache) và URL đã cắt query!
        var summaryRes = await adminCtrl.GetSummary(_clientId, days: 7, onlyFlagged: false, search: null, CancellationToken.None);
        var summaryOk = Assert.IsType<OkObjectResult>(summaryRes.Result);
        var summary = ((ApiResponse<WebSafetySummaryDto>)summaryOk.Value!).Data!;

        Assert.Equal(3, summary.TotalVisits);
        Assert.Equal(2, summary.GamblingAlertCount);
        Assert.Contains(summary.GamblingAlerts, a => a.Domain == "kubet88.com" && a.Source == "BrowserHistory");
        Assert.Contains(summary.GamblingAlerts, a => a.Domain == "sunwin.vin" && a.Source == "DnsCache");
        Assert.DoesNotContain(summary.RecentVisits, v => v.SafeUrl.Contains("secret123"));
        Assert.DoesNotContain(summary.RecentVisits, v => v.Domain == "microsoft.com");
    }

    [Fact]
    public void ConsolidatedReportFormatter_ProducesCompleteVietnameseTxtReportWithoutSecrets()
    {
        var now = DateTimeOffset.UtcNow;
        var activity = new ActivityReportSummaryDto(
            _clientId,
            TotalMinutesToday: 95,
            TotalHoursToday: 1.58,
            TotalMinutesInRange: 240,
            TotalHoursInRange: 4.0,
            Sessions: [new DeviceSessionRecordDto(Guid.NewGuid(), _clientId, now.AddHours(-3), now.AddHours(-2), now.AddHours(-1), 60, "SystemShutdown")],
            AppUsages: [new AppUsageRecordDto(Guid.NewGuid(), _clientId, "2026-12-31", "browser", "Cốc Cốc", now.AddHours(-2), now.AddHours(-1), 45.5, 2)],
            Downloads: [new DownloadActivityRecordDto(Guid.NewGuid(), _clientId, "bai-tap.pdf", ".pdf", 524288, now.AddMinutes(-30))],
            GeneratedAtUtc: now);

        var web = new WebSafetySummaryDto(
            _clientId, 7, 2, 1, 2,
            GamblingAlerts: [new WebVisitRecordDto(Guid.NewGuid(), _clientId, "Cốc Cốc", "kubet88.com", "https://kubet88.com/", "Kubet", 1, now.AddMinutes(-15), true, "Nghi ngờ web đỏ đen", "BrowserHistory")],
            RecentVisits: [new WebVisitRecordDto(Guid.NewGuid(), _clientId, "Cốc Cốc", "kubet88.com", "https://kubet88.com/", "Kubet", 1, now.AddMinutes(-15), true, "Nghi ngờ web đỏ đen", "BrowserHistory")]);

        var logs = new List<AuditLogDto>
        {
            new(Guid.NewGuid(), AuditEventType.SettingsUpdated, AuditStatus.Success, "ADMIN", _clientId, "Cập nhật chính sách Bearer topsecret123", null, "26.10.0.10", now)
        };

        var txt = ConsolidatedReportFormatter.BuildTextReport("Laptop Em Minh", 7, activity, web, logs);

        Assert.Contains("Laptop Em Minh", txt);
        Assert.Contains("[1] LỊCH SỬ MỞ MÁY / TẮT MÁY", txt);
        Assert.Contains("[2] CẢNH BÁO WEB ĐỎ ĐEN", txt);
        Assert.Contains("[3] LỊCH SỬ DUYỆT WEB", txt);
        Assert.Contains("[4] CÁC ỨNG DỤNG ĐÃ MỞ", txt);
        Assert.Contains("Cốc Cốc", txt);
        Assert.Contains("kubet88.com", txt);
        Assert.Contains("bai-tap.pdf", txt);
        Assert.DoesNotContain("topsecret123", txt);
    }

    private WebSafetyController CreateController(Guid deviceId, DeviceRole role, string name)
    {
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new WebSafetyController(_dbContext, _hubContext, auditLogger);

        var claims = new[]
        {
            new Claim(AuthConstants.ClaimDeviceId, deviceId.ToString()),
            new Claim(AuthConstants.ClaimDeviceName, name),
            new Claim(ClaimTypes.Role, role.ToString())
        };

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        };
        return controller;
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    private sealed class WebTestHubContext : IHubContext<FamilyManagerHub>
    {
        public IHubClients Clients { get; } = new NoOpHubClients();
        public IGroupManager Groups => throw new NotImplementedException();

        private sealed class NoOpHubClients : IHubClients
        {
            private static readonly IClientProxy Proxy = new NoOpClientProxy();
            public IClientProxy All => Proxy;
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy;
            public IClientProxy Client(string connectionId) => Proxy;
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy;
            public IClientProxy Group(string groupName) => Proxy;
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy;
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy;
            public IClientProxy User(string userId) => Proxy;
            public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy;
        }

        private sealed class NoOpClientProxy : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
