using System.Security.Claims;
using FamilyLaptopManager.Server.Controllers;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class NotificationSupportTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientId = Guid.NewGuid();
    private readonly NoOpHubContext _hubContext = new();

    public NotificationSupportTests()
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
            Role = DeviceRole.Client
        });
        _dbContext.SaveChanges();
    }

    [Fact]
    public async Task Admin_CanSendNotification_AndClientCanMarkRead()
    {
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new NotificationsController(_dbContext, _hubContext, auditLogger)
        {
            ControllerContext = BuildContext(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11")
        };

        var sent = await controller.SendNotification(
            new SendNotificationRequestDto(_clientId, "Nhắc giờ nghỉ", "15 phút nữa nghỉ ngơi nhé!"),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(sent.Result);
        var payload = Assert.IsType<ApiResponse<NotificationDto>>(ok.Value);
        Assert.False(payload.Data!.IsRead);

        controller.ControllerContext = BuildContext(_clientId, DeviceRole.Client, "CLIENT-WIN10");
        var read = await controller.MarkAsRead(payload.Data.Id, CancellationToken.None);
        var readOk = Assert.IsType<OkObjectResult>(read.Result);
        Assert.True(((ApiResponse<NotificationDto>)readOk.Value!).Data!.IsRead);
    }

    [Fact]
    public async Task SupportSession_RequiresExplicitClientConsent_AndClientCanEndAnytime()
    {
        var req = new SupportRequest
        {
            DeviceId = _clientId,
            Subject = "Cần giúp cài Visual Studio",
            Description = "Báo lỗi đường dẫn.",
            Status = SupportRequestStatus.Open,
            SessionState = SupportSessionState.None
        };
        _dbContext.SupportRequests.Add(req);
        await _dbContext.SaveChangesAsync();

        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new SupportSessionsController(_dbContext, _hubContext, auditLogger)
        {
            ControllerContext = BuildContext(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11")
        };

        // 1. Admin đề nghị mở phiên -> WaitingClientConsent
        var requested = await controller.RequestSession(req.Id, CancellationToken.None);
        var reqOk = Assert.IsType<OkObjectResult>(requested.Result);
        Assert.Equal(SupportSessionState.WaitingClientConsent, ((ApiResponse<SupportRequestDto>)reqOk.Value!).Data!.SessionState);

        // 2. Admin KHÔNG được tự chấp thuận thay Client!
        var adminBypass = await controller.SubmitClientConsent(req.Id, new SupportSessionConsentDto(true), CancellationToken.None);
        var forbidden = Assert.IsType<ObjectResult>(adminBypass.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);

        // 3. Client chấp thuận -> Active
        controller.ControllerContext = BuildContext(_clientId, DeviceRole.Client, "CLIENT-WIN10");
        var accepted = await controller.SubmitClientConsent(req.Id, new SupportSessionConsentDto(true), CancellationToken.None);
        var accOk = Assert.IsType<OkObjectResult>(accepted.Result);
        Assert.Equal(SupportSessionState.Active, ((ApiResponse<SupportRequestDto>)accOk.Value!).Data!.SessionState);

        // 4. Client kết thúc phiên ngay lập tức -> EndedByClient
        var ended = await controller.EndSession(req.Id, CancellationToken.None);
        var endOk = Assert.IsType<OkObjectResult>(ended.Result);
        Assert.Equal(SupportSessionState.EndedByClient, ((ApiResponse<SupportRequestDto>)endOk.Value!).Data!.SessionState);

        var logs = await _dbContext.AuditLogs.ToListAsync();
        Assert.Contains(logs, l => l.EventType == AuditEventType.AuthorizationDenied);
        Assert.Contains(logs, l => l.EventType == AuditEventType.SupportSessionEnded);
    }

    private static ControllerContext BuildContext(Guid deviceId, DeviceRole role, string deviceName) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(AuthConstants.ClaimDeviceId, deviceId.ToString()),
                new Claim(AuthConstants.ClaimDeviceName, deviceName),
                new Claim(ClaimTypes.Role, role.ToString())
            ], "TestAuth"))
        }
    };

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    private sealed class NoOpHubContext : IHubContext<FamilyManagerHub>
    {
        public IHubClients Clients { get; } = new NoOpHubClients();
        public IGroupManager Groups { get; } = new NoOpGroupManager();
    }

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
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NoOpGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
