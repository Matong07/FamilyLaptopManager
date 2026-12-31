using System.Security.Claims;
using System.Text.Json;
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

public sealed class ClientPortalTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientAId = Guid.NewGuid();
    private readonly Guid _clientBId = Guid.NewGuid();

    public ClientPortalTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<FamilyManagerDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FamilyManagerDbContext(options);
        _dbContext.Database.EnsureCreated();

        _dbContext.PairedDevices.AddRange(
            new PairedDevice { Id = _clientAId, DeviceName = "CLIENT-A", Role = DeviceRole.Client },
            new PairedDevice { Id = _clientBId, DeviceName = "CLIENT-B", Role = DeviceRole.Client });

        _dbContext.ScreenTimePolicies.Add(new ScreenTimePolicy
        {
            DeviceId = _clientAId,
            IsEnabled = true,
            DailyLimitMinutes = 120,
            WarningBeforeMinutes = 15,
            ScheduleRulesJson = "[]"
        });

        _dbContext.AppPolicies.Add(new AppPolicyRule
        {
            DeviceId = _clientAId,
            ApplicationName = "VS Code",
            Publisher = "Microsoft",
            Category = AppCategory.Study,
            IsRestricted = false
        });

        _dbContext.SaveChanges();
    }

    [Fact]
    public async Task Client_CanReadOwnPolicies_ButCannotReadOtherDevicePolicies()
    {
        var controller = CreateController(_clientAId, DeviceRole.Client, "CLIENT-A");

        var ownResult = await controller.GetScreenTimePolicy(_clientAId, CancellationToken.None);
        var okObj = Assert.IsType<OkObjectResult>(ownResult.Result);
        var payload = Assert.IsType<ApiResponse<ScreenTimePolicyDto?>>(okObj.Value);
        Assert.True(payload.Success);
        Assert.Equal(120, payload.Data!.DailyLimitMinutes);

        var otherResult = await controller.GetScreenTimePolicy(_clientBId, CancellationToken.None);
        Assert.IsType<ForbidResult>(otherResult.Result);
    }

    [Fact]
    public async Task Client_CanCreateAndCancelSupportRequest_WithAuditLogs()
    {
        var controller = CreateController(_clientAId, DeviceRole.Client, "CLIENT-A");

        var created = await controller.CreateSupportRequest(
            new CreateSupportRequestDto("Không mở được bài giảng", "Trình duyệt báo lỗi chứng chỉ."),
            CancellationToken.None);
        var okCreate = Assert.IsType<OkObjectResult>(created.Result);
        var createPayload = Assert.IsType<ApiResponse<SupportRequestDto>>(okCreate.Value);
        Assert.True(createPayload.Success);
        Assert.Equal(SupportRequestStatus.Open, createPayload.Data!.Status);

        var cancelled = await controller.CancelSupportRequest(createPayload.Data.Id, CancellationToken.None);
        var okCancel = Assert.IsType<OkObjectResult>(cancelled.Result);
        var cancelPayload = Assert.IsType<ApiResponse<SupportRequestDto>>(okCancel.Value);
        Assert.Equal(SupportRequestStatus.Cancelled, cancelPayload.Data!.Status);

        var logs = await _dbContext.AuditLogs.ToListAsync();
        Assert.Contains(logs, l => l.EventType == AuditEventType.SupportRequested);
        Assert.Contains(logs, l => l.EventType == AuditEventType.SupportSessionEnded);
    }

    [Fact]
    public void ClientPolicySnapshot_RoundTripsJsonForOfflineCache()
    {
        var snapshot = new ClientPolicySnapshotDto(
            _clientAId,
            new ScreenTimePolicyDto(Guid.NewGuid(), _clientAId, true, 90, 10, false, null, [], DateTimeOffset.UtcNow),
            [new AppPolicyDto(Guid.NewGuid(), _clientAId, "Khan Academy", "Khan", null, AppCategory.Study, false, false, DateTimeOffset.UtcNow)],
            DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(snapshot);
        var restored = JsonSerializer.Deserialize<ClientPolicySnapshotDto>(json);

        Assert.NotNull(restored);
        Assert.Equal(90, restored!.ScreenTimePolicy!.DailyLimitMinutes);
        Assert.Single(restored.AppPolicies);
    }

    private ClientPortalController CreateController(Guid deviceId, DeviceRole role, string deviceName)
    {
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        var controller = new ClientPortalController(_dbContext, auditLogger);

        var claims = new[]
        {
            new Claim(AuthConstants.ClaimDeviceId, deviceId.ToString()),
            new Claim(AuthConstants.ClaimDeviceName, deviceName),
            new Claim(ClaimTypes.Role, role.ToString())
        };

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"))
            }
        };

        return controller;
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
