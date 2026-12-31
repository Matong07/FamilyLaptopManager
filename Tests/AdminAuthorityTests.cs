using System.Security.Claims;
using FamilyLaptopManager.Server.Controllers;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class AdminAuthorityTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientId = Guid.NewGuid();
    private readonly Guid _otherClientId = Guid.NewGuid();

    public AdminAuthorityTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<FamilyManagerDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FamilyManagerDbContext(options);
        _dbContext.Database.EnsureCreated();

        _dbContext.PairedDevices.AddRange(
            new PairedDevice
            {
                Id = _clientId,
                DeviceName = "CLIENT-WIN10",
                Role = DeviceRole.Client,
                IsPaired = false,
                IsRevoked = true,
                TokenVersion = 2
            },
            new PairedDevice
            {
                Id = _otherClientId,
                DeviceName = "CLIENT-OTHER",
                Role = DeviceRole.Client,
                IsPaired = true,
                IsRevoked = false,
                TokenVersion = 1
            });
        _dbContext.SaveChanges();
    }

    [Fact]
    public async Task Admin_CanRestoreRevokedDevice_AndRotateTokenVersion()
    {
        var controller = CreateController(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11");

        var result = await controller.RestoreDevice(_clientId, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<ApiResponse<RestoreDeviceResponseDto>>(ok.Value);

        Assert.True(payload.Success);
        Assert.Equal(3, payload.Data!.TokenVersion);
        Assert.False(string.IsNullOrWhiteSpace(payload.Data.NewDeviceToken));

        var deviceInDb = await _dbContext.PairedDevices.SingleAsync(d => d.Id == _clientId);
        Assert.True(deviceInDb.IsPaired);
        Assert.False(deviceInDb.IsRevoked);
        Assert.DoesNotContain(payload.Data.NewDeviceToken, deviceInDb.TokenHash);
    }

    [Fact]
    public async Task Admin_CanUpdateClientConfig_AndClientCannotReadOtherDeviceConfig()
    {
        var controller = CreateController(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11");

        var updated = await controller.UpdateClientConfig(
            _clientId,
            new UpdateClientRemoteConfigRequestDto(
                HeartbeatIntervalSeconds: 20,
                TelemetryIntervalSeconds: 45,
                AllowOfflinePolicyEnforcement: true,
                AutoNotifyPolicyChanges: true),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(updated.Result);
        var payload = Assert.IsType<ApiResponse<ClientRemoteConfigDto>>(ok.Value);
        Assert.Equal(20, payload.Data!.HeartbeatIntervalSeconds);
        Assert.Equal("ADMIN-WIN11", payload.Data.UpdatedByAdmin);

        // Client đọc được cấu hình của chính mình, nhưng bị chặn đọc máy khác
        controller.ControllerContext = BuildContext(_clientId, DeviceRole.Client, "CLIENT-WIN10");
        var own = await controller.GetClientConfig(_clientId, CancellationToken.None);
        Assert.IsType<OkObjectResult>(own.Result);

        var other = await controller.GetClientConfig(_otherClientId, CancellationToken.None);
        Assert.IsType<ForbidResult>(other.Result);
    }

    [Fact]
    public async Task Client_CanReportPolicyExecutionResult_AndItIsAudited()
    {
        var controller = CreateController(_clientId, DeviceRole.Client, "CLIENT-WIN10");

        var result = await controller.ReportPolicyExecution(
            new PolicyExecutionResultDto(_clientId, PolicyType.ScreenTime, true, "Đã áp dụng giới hạn 120 phút/ngày."),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.True(((ApiResponse<PolicyExecutionResultDto>)ok.Value!).Data!.AppliedSuccessfully);

        var log = await _dbContext.AuditLogs.SingleAsync();
        Assert.Equal(AuditEventType.PolicyApplied, log.EventType);
        Assert.Equal(AuditStatus.Success, log.Status);
    }

    private AdminAuthorityController CreateController(Guid deviceId, DeviceRole role, string name) =>
        new(_dbContext, new PolicyManagementTests.TestNoOpHubContext(), new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance))
        {
            ControllerContext = BuildContext(deviceId, role, name)
        };

    private static ControllerContext BuildContext(Guid deviceId, DeviceRole role, string name) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(AuthConstants.ClaimDeviceId, deviceId.ToString()),
                new Claim(AuthConstants.ClaimDeviceName, name),
                new Claim(ClaimTypes.Role, role.ToString())
            ], "TestAuth"))
        }
    };

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
