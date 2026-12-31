using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class DatabaseFoundationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;

    public DatabaseFoundationTests()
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
    public async Task CanPersistDeviceAndAuditLogWithRedaction()
    {
        var device = new PairedDevice
        {
            DeviceName = "LAPTOP-CLIENT",
            WindowsUserName = "em_hoc_tap",
            OperatingSystem = "Windows 10",
            Role = DeviceRole.Client,
            LastKnownVpnIp = "26.10.20.30",
            ServicePort = 5443,
            TokenHash = "sha256-sample-hash"
        };

        _dbContext.PairedDevices.Add(device);
        await _dbContext.SaveChangesAsync();

        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        await auditLogger.LogAsync(
            AuditEventType.DevicePaired,
            AuditStatus.Success,
            "Admin",
            "Ghép nối thiết bị với token=SECRET_SHOULD_NOT_APPEAR",
            deviceId: device.Id,
            sourceIp: "26.10.20.1");

        var savedLog = await _dbContext.AuditLogs.SingleAsync();
        Assert.Equal(device.Id, savedLog.DeviceId);
        Assert.DoesNotContain("SECRET_SHOULD_NOT_APPEAR", savedLog.Summary);
        Assert.Contains("token=[REDACTED]", savedLog.Summary);
    }

    [Fact]
    public async Task ScreenTimePolicy_EnforcesSinglePolicyPerDevice()
    {
        var device = new PairedDevice { DeviceName = "CLIENT-01", Role = DeviceRole.Client };
        _dbContext.PairedDevices.Add(device);
        await _dbContext.SaveChangesAsync();

        _dbContext.ScreenTimePolicies.Add(new ScreenTimePolicy { DeviceId = device.Id, DailyLimitMinutes = 120 });
        await _dbContext.SaveChangesAsync();

        _dbContext.ScreenTimePolicies.Add(new ScreenTimePolicy { DeviceId = device.Id, DailyLimitMinutes = 90 });
        await Assert.ThrowsAsync<DbUpdateException>(() => _dbContext.SaveChangesAsync());
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
