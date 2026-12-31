using System.Security.Claims;
using FamilyLaptopManager.Server.Controllers;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Policies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class RealtimeAndScreenTimeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;

    public RealtimeAndScreenTimeTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<FamilyManagerDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FamilyManagerDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    [Fact]
    public void ScreenTimeEvaluator_ComputesRemainingWarningLimitAndSchedule()
    {
        var deviceId = Guid.NewGuid();
        var policy = new ScreenTimePolicyDto(
            Guid.NewGuid(), deviceId, IsEnabled: true,
            DailyLimitMinutes: 120, WarningBeforeMinutes: 15,
            IsPaused: false, PausedUntilUtc: null,
            Rules: [new DailyScheduleRuleDto(DayOfWeek.Monday, new TimeOnly(19, 0), new TimeOnly(21, 0), "Giờ học tập", true)],
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        // Thứ Hai lúc 20:00 (2026-12-28 là Thứ Hai)
        var mondayEvening = new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.FromHours(7));

        var normal = ScreenTimePolicyEvaluator.Evaluate(deviceId, policy, usedMinutesToday: 60, mondayEvening);
        Assert.Equal(60, normal.RemainingMinutes);
        Assert.False(normal.IsWarningActive);
        Assert.False(normal.IsLimitReached);
        Assert.Contains("Giờ học tập", normal.ActiveScheduleLabel);

        var warning = ScreenTimePolicyEvaluator.Evaluate(deviceId, policy, usedMinutesToday: 110, mondayEvening);
        Assert.Equal(10, warning.RemainingMinutes);
        Assert.True(warning.IsWarningActive);
        Assert.False(warning.IsLimitReached);

        var limit = ScreenTimePolicyEvaluator.Evaluate(deviceId, policy, usedMinutesToday: 125, mondayEvening);
        Assert.Equal(0, limit.RemainingMinutes);
        Assert.True(limit.IsLimitReached);

        var pausedPolicy = policy with { IsPaused = true, PausedUntilUtc = mondayEvening.ToUniversalTime().AddMinutes(30) };
        var paused = ScreenTimePolicyEvaluator.Evaluate(deviceId, pausedPolicy, usedMinutesToday: 130, mondayEvening);
        Assert.True(paused.IsPaused);
        Assert.False(paused.IsLimitReached);
        Assert.False(paused.IsWarningActive);
    }

    [Fact]
    public async Task SecurityStatusController_SubmitActionDecision_AuditsUserCancelAndAccept()
    {
        var clientId = Guid.NewGuid();
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new SecurityStatusController(
            new SecurityStatusService(),
            new PolicyManagementTests.TestNoOpHubContext(),
            auditLogger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(AuthConstants.ClaimDeviceId, clientId.ToString()),
                        new Claim(AuthConstants.ClaimDeviceName, "CLIENT-WIN10"),
                        new Claim(ClaimTypes.Role, nameof(DeviceRole.Client))
                    ], "TestAuth"))
                }
            }
        };

        var declined = await controller.SubmitActionDecision(
            new RemoteActionDecisionDto(Guid.NewGuid(), clientId, RemoteActionType.Restart, false, false, "Đang làm bài tập", DateTimeOffset.UtcNow),
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(declined.Result);

        var accepted = await controller.SubmitActionDecision(
            new RemoteActionDecisionDto(Guid.NewGuid(), clientId, RemoteActionType.LockScreen, true, true, "Đã khóa màn hình", DateTimeOffset.UtcNow),
            CancellationToken.None);
        Assert.IsType<OkObjectResult>(accepted.Result);

        var logs = await _dbContext.AuditLogs.OrderBy(l => l.TimestampUtc).ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Equal(AuditStatus.CancelledByUser, logs[0].Status);
        Assert.Equal(AuditStatus.Success, logs[1].Status);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
