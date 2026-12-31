using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FamilyLaptopManager.Tests;

public sealed class PairingAndSecurityTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FamilyManagerDbContext _dbContext;
    private readonly PairingService _pairingService;

    public PairingAndSecurityTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var dbOptions = new DbContextOptionsBuilder<FamilyManagerDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FamilyManagerDbContext(dbOptions);
        _dbContext.Database.EnsureCreated();

        var secOptions = Options.Create(new SecurityOptions
        {
            TokenIssuer = "FLM-Test",
            TokenAudience = "FLM-Test-Devices",
            AccessTokenLifetimeMinutes = 30,
            PairingCodeLifetimeSeconds = 180
        });

        var keyStore = new InMemorySecretStore();
        var keyProvider = new JwtSigningKeyProvider(keyStore, NullLogger<JwtSigningKeyProvider>.Instance);
        var tokenService = new TokenService(keyProvider, secOptions);
        var auditLogger = new AuditLogger(_dbContext, NullLogger<AuditLogger>.Instance);
        _pairingService = new PairingService(_dbContext, tokenService, auditLogger, secOptions);
    }

    [Fact]
    public void CryptoHelper_HashAndVerifySecret_UsesSaltedHashAndConstantTimeVerify()
    {
        var secret = CryptoHelper.GenerateDeviceToken();
        var hash1 = CryptoHelper.HashSecret(secret);
        var hash2 = CryptoHelper.HashSecret(secret);

        Assert.NotEqual(hash1, hash2); // Khác salt mỗi lần băm
        Assert.DoesNotContain(secret, hash1);
        Assert.True(CryptoHelper.VerifySecret(secret, hash1));
        Assert.True(CryptoHelper.VerifySecret(secret, hash2));
        Assert.False(CryptoHelper.VerifySecret(secret + "x", hash1));
    }

    [Fact]
    public async Task PairingCode_IsSingleUse_AndNeverStoresPlaintextSecrets()
    {
        var created = await _pairingService.CreatePairingCodeAsync(
            new CreatePairingCodeRequestDto(DeviceRole.Admin, "Laptop Admin Win11"),
            "LocalOperator",
            "127.0.0.1");

        Assert.True(created.Success);
        Assert.NotNull(created.Data);

        var sessionInDb = await _dbContext.PairingSessions.SingleAsync();
        Assert.DoesNotContain(
            CryptoHelper.NormalizePairingCode(created.Data.PairingCode),
            sessionInDb.CodeHash);

        var paired = await _pairingService.CompletePairingAsync(
            new CompletePairingRequestDto(
                created.Data.PairingCode.ToLowerInvariant().Replace("-", " "),
                "ADMIN-WIN11",
                "chu_may",
                "Windows 11",
                "26.10.0.10",
                5443),
            "26.10.0.10");

        Assert.True(paired.Success);
        Assert.NotNull(paired.Data);
        Assert.Equal(DeviceRole.Admin, paired.Data.Role);
        Assert.False(string.IsNullOrWhiteSpace(paired.Data.DeviceToken));
        Assert.False(string.IsNullOrWhiteSpace(paired.Data.AccessToken));

        var deviceInDb = await _dbContext.PairedDevices.SingleAsync();
        Assert.DoesNotContain(paired.Data.DeviceToken, deviceInDb.TokenHash);

        // Dùng lại cùng mã ghép nối lần thứ hai phải bị từ chối
        var replay = await _pairingService.CompletePairingAsync(
            new CompletePairingRequestDto(
                created.Data.PairingCode,
                "ATTACKER-PC",
                "stranger",
                "Windows 10",
                "26.99.99.99",
                5443),
            "26.99.99.99");

        Assert.False(replay.Success);
        Assert.Equal("PAIRING_SESSION_EXPIRED", replay.ErrorCode);

        // Không được lộ mã ghép nối hay device token trong nhật ký
        var logs = await _dbContext.AuditLogs.ToListAsync();
        foreach (var log in logs)
        {
            Assert.DoesNotContain(paired.Data.DeviceToken, log.Summary);
            Assert.DoesNotContain(created.Data.PairingCode, log.Summary);
        }
    }

    [Fact]
    public async Task PairingCode_LocksOutAfterFiveWrongAttempts()
    {
        var created = await _pairingService.CreatePairingCodeAsync(
            new CreatePairingCodeRequestDto(DeviceRole.Admin),
            "LocalOperator",
            "127.0.0.1");

        Assert.True(created.Success);

        for (var i = 1; i <= 5; i++)
        {
            var attempt = await _pairingService.CompletePairingAsync(
                new CompletePairingRequestDto("ZZZZ-ZZZZ", "INTRUDER", "x", "Win10", "26.1.1.1"),
                "26.1.1.1");
            Assert.False(attempt.Success);
            if (i == 5)
            {
                Assert.Equal("PAIRING_LOCKED", attempt.ErrorCode);
            }
        }

        // Sau 5 lần sai, kể cả mã đúng cũng phải bị từ chối
        var afterLock = await _pairingService.CompletePairingAsync(
            new CompletePairingRequestDto(created.Data!.PairingCode, "ADMIN", "owner", "Win11", "26.2.2.2"),
            "26.2.2.2");
        Assert.False(afterLock.Success);
        Assert.Equal("PAIRING_SESSION_EXPIRED", afterLock.ErrorCode);
    }

    [Fact]
    public async Task RotateAndRevokeToken_ImmediatelyInvalidateOldCredentials()
    {
        var code = await _pairingService.CreatePairingCodeAsync(
            new CreatePairingCodeRequestDto(DeviceRole.Admin), "LocalOperator", "127.0.0.1");
        var paired = await _pairingService.CompletePairingAsync(
            new CompletePairingRequestDto(code.Data!.PairingCode, "ADMIN", "owner", "Win11", "26.10.0.10"),
            "26.10.0.10");

        var deviceId = paired.Data!.DeviceId;
        var originalToken = paired.Data.DeviceToken;

        Assert.True(await _pairingService.IsTokenActiveAsync(deviceId, 1));

        // Cấp mới JWT bằng token hợp lệ thành công
        var issued = await _pairingService.IssueTokenAsync(new TokenRequestDto(deviceId, originalToken), "26.10.0.10");
        Assert.True(issued.Success);

        // Xoay vòng token: v1 lập tức vô hiệu, token cũ bị từ chối
        var rotated = await _pairingService.RotateDeviceTokenAsync(deviceId, "ADMIN", "26.10.0.10");
        Assert.True(rotated.Success);
        Assert.Equal(2, rotated.Data!.TokenVersion);
        Assert.False(await _pairingService.IsTokenActiveAsync(deviceId, 1));
        Assert.True(await _pairingService.IsTokenActiveAsync(deviceId, 2));

        var reuseOldToken = await _pairingService.IssueTokenAsync(new TokenRequestDto(deviceId, originalToken), "26.10.0.10");
        Assert.False(reuseOldToken.Success);

        // Thu hồi quyền: cả v2 và token mới đều bị vô hiệu
        var revoked = await _pairingService.RevokeDeviceAsync(deviceId, "Mất máy hoặc đổi thiết bị", "ADMIN", "26.10.0.10");
        Assert.True(revoked.Success);
        Assert.False(revoked.Data!.IsPaired);
        Assert.False(await _pairingService.IsTokenActiveAsync(deviceId, 2));

        var afterRevoke = await _pairingService.IssueTokenAsync(
            new TokenRequestDto(deviceId, rotated.Data.NewDeviceToken), "26.10.0.10");
        Assert.False(afterRevoke.Success);
        Assert.Equal("DEVICE_UNAUTHORIZED", afterRevoke.ErrorCode);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _data = new();

        public Task SaveSecretAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            _data[key] = value;
            return Task.CompletedTask;
        }

        public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_data.TryGetValue(key, out var value) ? value : null);

        public Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
        {
            _data.Remove(key);
            return Task.CompletedTask;
        }
    }
}
