using System.Security.Claims;
using FamilyLaptopManager.Server.Controllers;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class TelemetryAndSecurityTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;

    public TelemetryAndSecurityTests()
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
    public async Task SystemTelemetryService_CapturesRealHardwareSnapshot()
    {
        var service = new SystemTelemetryService(
            new VpnInterfaceDetector(),
            Options.Create(new NetworkOptions()));

        var snapshot = await service.CaptureSnapshotAsync();

        Assert.Equal(Environment.MachineName, snapshot.DeviceName);
        Assert.True(snapshot.DiskTotalGb > 0);
        Assert.InRange(snapshot.CpuUsagePercent, 0, 100);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(snapshot.RamTotalMb > 0);
        }
        Assert.True((DateTimeOffset.UtcNow - snapshot.CapturedAtUtc).TotalSeconds < 10);
    }

    [Theory]
    [InlineData(RemoteActionType.Restart, false, AuditStatus.Success)]
    [InlineData(RemoteActionType.Shutdown, false, AuditStatus.Success)]
    [InlineData(RemoteActionType.LockScreen, false, AuditStatus.Success)]
    [InlineData(RemoteActionType.DefenderQuickScan, false, AuditStatus.Success)]
    [InlineData(RemoteActionType.CheckWindowsUpdate, false, AuditStatus.Success)]
    public async Task SecurityStatusController_ExecutesAdminActionsDirectlyAndLogs(
        RemoteActionType actionType,
        bool expectedConsent,
        AuditStatus expectedStatus)
    {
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
                        new Claim(AuthConstants.ClaimDeviceName, "ADMIN-WIN11"),
                        new Claim(ClaimTypes.Role, nameof(DeviceRole.Admin))
                    ], "TestAuth"))
                }
            }
        };

        var result = await controller.RequestAction(
            new RemoteActionRequestDto(Guid.NewGuid(), actionType, "Test action"),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<ApiResponse<RemoteActionResponseDto>>(ok.Value);
        Assert.Equal(expectedConsent, payload.Data!.RequiresUserConfirmation);
        Assert.Equal(expectedStatus, payload.Data.Status);

        var log = await _dbContext.AuditLogs.SingleAsync();
        Assert.Equal(expectedStatus, log.Status);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
