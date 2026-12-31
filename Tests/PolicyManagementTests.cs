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

public sealed class PolicyManagementTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientId = Guid.NewGuid();

    public PolicyManagementTests()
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
    public async Task ScreenTimePolicy_CanUpsertExtendPauseAndRestore()
    {
        var controller = CreateController();

        var created = await controller.UpsertScreenTimePolicy(
            _clientId,
            new UpdateScreenTimePolicyRequestDto(true, 120, 15,
            [new DailyScheduleRuleDto(DayOfWeek.Monday, new TimeOnly(19, 0), new TimeOnly(21, 0), "Giờ học", true)]),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(created.Result);
        var payload = Assert.IsType<ApiResponse<ScreenTimePolicyDto>>(ok.Value);
        Assert.Equal(120, payload.Data!.DailyLimitMinutes);

        var extended = await controller.ExtendScreenTime(_clientId, new ExtendScreenTimeRequestDto(30, "Làm bài tập"), CancellationToken.None);
        var extOk = Assert.IsType<OkObjectResult>(extended.Result);
        Assert.Equal(150, ((ApiResponse<ScreenTimePolicyDto>)extOk.Value!).Data!.DailyLimitMinutes);

        var paused = await controller.PauseScreenTimePolicy(_clientId, new PausePolicyRequestDto(true, 60, "Học online"), CancellationToken.None);
        var pauseOk = Assert.IsType<OkObjectResult>(paused.Result);
        Assert.True(((ApiResponse<ScreenTimePolicyDto>)pauseOk.Value!).Data!.IsPaused);

        var resumed = await controller.PauseScreenTimePolicy(_clientId, new PausePolicyRequestDto(false), CancellationToken.None);
        var resOk = Assert.IsType<OkObjectResult>(resumed.Result);
        Assert.False(((ApiResponse<ScreenTimePolicyDto>)resOk.Value!).Data!.IsPaused);
    }

    [Fact]
    public async Task UpdateAppPolicy_ProtectsSystemAppsFromRestriction()
    {
        var sysRule = new AppPolicyRule
        {
            DeviceId = _clientId,
            ApplicationName = "Windows Defender",
            Category = AppCategory.System,
            IsRestricted = false
        };
        _dbContext.AppPolicies.Add(sysRule);
        await _dbContext.SaveChangesAsync();

        var controller = CreateController();
        var result = await controller.UpdateAppPolicy(
            _clientId,
            sysRule.Id,
            new UpdateAppPolicyRequestDto(AppCategory.System, IsRestricted: true),
            CancellationToken.None);

        var badReq = Assert.IsType<BadRequestObjectResult>(result.Result);
        var payload = Assert.IsType<ApiResponse<AppPolicyDto>>(badReq.Value);
        Assert.Equal("SYSTEM_APP_PROTECTED", payload.ErrorCode);
    }

    [Fact]
    public void InstalledApplicationScanner_ReturnsWithoutThrowing()
    {
        var scanner = new InstalledApplicationScanner();
        var apps = scanner.ScanInstalledApplications();
        Assert.NotNull(apps);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotEmpty(apps);
        }
    }

    private PoliciesController CreateController()
    {
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new PoliciesController(_dbContext, new InstalledApplicationScanner(), new TestNoOpHubContext(), auditLogger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(AuthConstants.ClaimDeviceName, "ADMIN-WIN11"),
                        new Claim(ClaimTypes.Role, nameof(DeviceRole.Admin))
                    ], "TestAuth"))
                }
            }
        };
        return controller;
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    internal sealed class TestNoOpHubContext : IHubContext<FamilyManagerHub>
    {
        public IHubClients Clients { get; } = new ClientsImpl();
        public IGroupManager Groups { get; } = new GroupsImpl();

        private sealed class ClientsImpl : IHubClients
        {
            private static readonly IClientProxy Proxy = new ProxyImpl();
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

        private sealed class ProxyImpl : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class GroupsImpl : IGroupManager
        {
            public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
