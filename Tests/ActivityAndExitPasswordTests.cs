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

public sealed class ActivityAndExitPasswordTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly Guid _clientId = Guid.NewGuid();

    public ActivityAndExitPasswordTests()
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

    [Fact]
    public async Task ActivityReports_TracksSessionsAppsDownloadsAndComputesTotals()
    {
        var controller = CreateController(_clientId, DeviceRole.Client, "CLIENT-WIN10");
        var sessionId = Guid.NewGuid();
        var boot = DateTimeOffset.UtcNow.AddHours(-2);
        var start = DateTimeOffset.UtcNow.AddMinutes(-90);
        var end = DateTimeOffset.UtcNow.AddMinutes(-30);

        // 1. Báo cáo mở máy & tắt máy (60 phút)
        await controller.ReportSession(new ReportSessionEventRequestDto(_clientId, sessionId, boot, start, null, "Running"), CancellationToken.None);
        var ended = await controller.ReportSession(new ReportSessionEventRequestDto(_clientId, sessionId, boot, start, end, "SystemShutdown"), CancellationToken.None);
        var endOk = Assert.IsType<OkObjectResult>(ended.Result);
        Assert.InRange(((ApiResponse<DeviceSessionRecordDto>)endOk.Value!).Data!.DurationMinutes, 59.5, 60.5);

        // 2. Báo cáo ứng dụng đã mở
        var today = DateTimeOffset.Now.ToString("yyyy-MM-dd");
        await controller.ReportAppUsageBatch(new ReportAppUsageBatchRequestDto(_clientId, today, 60,
            [new ActiveAppSampleDto("Code", "Visual Studio Code", true)]), CancellationToken.None);
        await controller.ReportAppUsageBatch(new ReportAppUsageBatchRequestDto(_clientId, today, 60,
            [new ActiveAppSampleDto("Code", "Visual Studio Code", false)]), CancellationToken.None);

        // 3. Báo cáo tải xuống
        await controller.ReportDownload(new ReportDownloadRequestDto(_clientId, "bai_tap_toan.pdf", ".pdf", 512000, DateTimeOffset.UtcNow), CancellationToken.None);

        // 4. Admin truy vấn báo cáo tổng hợp
        controller.ControllerContext = BuildContext(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11");
        var reportRes = await controller.GetActivityReport(_clientId, days: 7, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(reportRes.Result);
        var summary = ((ApiResponse<ActivityReportSummaryDto>)ok.Value!).Data!;

        Assert.Single(summary.Sessions);
        Assert.Equal("SystemShutdown", summary.Sessions[0].EndReason);
        Assert.InRange(summary.TotalHoursInRange, 0.99, 1.01);

        Assert.Single(summary.AppUsages);
        Assert.Equal("Visual Studio Code", summary.AppUsages[0].ApplicationName);
        Assert.Equal(2.0, summary.AppUsages[0].DurationMinutes);
        Assert.Equal(1, summary.AppUsages[0].LaunchCount);

        Assert.Single(summary.Downloads);
        Assert.Equal("bai_tap_toan.pdf", summary.Downloads[0].FileName);
    }

    [Fact]
    public async Task AdminExitPassword_HashesSecretVerifiesCorrectlyAndAuditsFailures()
    {
        var controller = CreateController(Guid.NewGuid(), DeviceRole.Admin, "ADMIN-WIN11");

        // Mật khẩu ngắn < 6 ký tự bị từ chối
        var weak = await controller.SetExitPassword(new SetAdminExitPasswordRequestDto("123"), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(weak.Result);

        // Đặt mật khẩu mạnh — không lưu dạng văn bản thuần
        const string plainPwd = "AdminSecret#2026";
        var setRes = await controller.SetExitPassword(new SetAdminExitPasswordRequestDto(plainPwd), CancellationToken.None);
        var setOk = Assert.IsType<OkObjectResult>(setRes.Result);
        var policy = ((ApiResponse<AdminExitPasswordPolicyDto>)setOk.Value!).Data!;
        Assert.True(policy.IsPasswordConfigured);
        Assert.DoesNotContain(plainPwd, policy.PasswordHash!);

        // Client kiểm tra sai mật khẩu -> Verified=false + ghi AuditDenied
        controller.ControllerContext = BuildContext(_clientId, DeviceRole.Client, "CLIENT-WIN10");
        var wrongRes = await controller.VerifyExitPassword(new VerifyExitPasswordRequestDto("WrongPass", "ExitClient"), CancellationToken.None);
        var wrongOk = Assert.IsType<OkObjectResult>(wrongRes.Result);
        Assert.False(((ApiResponse<VerifyExitPasswordResponseDto>)wrongOk.Value!).Data!.Verified);

        // Client kiểm tra đúng mật khẩu -> Verified=true
        var rightRes = await controller.VerifyExitPassword(new VerifyExitPasswordRequestDto(plainPwd, "ExitClient"), CancellationToken.None);
        var rightOk = Assert.IsType<OkObjectResult>(rightRes.Result);
        Assert.True(((ApiResponse<VerifyExitPasswordResponseDto>)rightOk.Value!).Data!.Verified);

        // Kiểm tra: loopback cục bộ (127.0.0.1) chưa đăng nhập vẫn đọc được policy băm, nhưng IP từ xa lạ bị chặn 401
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { Connection = { RemoteIpAddress = System.Net.IPAddress.Loopback } }
        };
        var localPolicyRes = await controller.GetExitPasswordPolicy(CancellationToken.None);
        Assert.IsType<OkObjectResult>(localPolicyRes.Result);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { Connection = { RemoteIpAddress = System.Net.IPAddress.Parse("26.9.9.9") } }
        };
        var remoteUnauthRes = await controller.GetExitPasswordPolicy(CancellationToken.None);
        Assert.IsType<UnauthorizedObjectResult>(remoteUnauthRes.Result);

        var logs = await _dbContext.AuditLogs.ToListAsync();
        Assert.Contains(logs, l => l.EventType == AuditEventType.AuthorizationDenied);
        foreach (var l in logs)
        {
            Assert.DoesNotContain(plainPwd, l.Summary);
        }
    }

    [Fact]
    public async Task SecurityStatusService_QueriesRealFirewallDefenderUpdateOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var svc = new SecurityStatusService();
        var status = await svc.CheckStatusAsync();

        Assert.Contains("=", status.WindowsFirewallStatus);
        Assert.DoesNotContain("Không truy vấn được", status.WindowsFirewallStatus);
        Assert.DoesNotContain("Không truy vấn được", status.WindowsUpdateStatus);
    }

    private ActivityReportsController CreateController(Guid deviceId, DeviceRole role, string name) =>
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
