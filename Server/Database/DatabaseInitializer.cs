using FamilyLaptopManager.Shared.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Server.Database;

/// <summary>
/// Khởi tạo cơ sở dữ liệu SQLite, bật chế độ WAL để an toàn khi đọc/ghi đồng thời
/// và áp dụng chính sách dọn dẹp nhật ký cũ theo cấu hình.
/// </summary>
public sealed class DatabaseInitializer(
    FamilyManagerDbContext dbContext,
    IOptions<SecurityOptions> securityOptions,
    ILogger<DatabaseInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var dataSource = dbContext.Database.GetDbConnection().DataSource;
        if (!string.IsNullOrWhiteSpace(dataSource) && !dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(dataSource));
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        await dbContext.Database.EnsureCreatedAsync(cancellationToken);

        // Bật WAL mode và foreign keys trên SQLite.
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken);
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", cancellationToken);

        await EnsurePhase2SchemaAsync(cancellationToken);
        await PurgeExpiredAuditLogsAsync(cancellationToken);

        logger.LogInformation("Cơ sở dữ liệu SQLite đã sẵn sàng.");
    }

    private async Task EnsurePhase2SchemaAsync(CancellationToken cancellationToken)
    {
        // Đảm bảo tương thích nâng cấp từ DB Giai đoạn 1 mà không làm mất dữ liệu.
        var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conn = dbContext.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
        {
            await conn.OpenAsync(cancellationToken);
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info('paired_devices');";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                existingColumns.Add(reader.GetString(1));
            }
        }

        if (!existingColumns.Contains("TokenVersion"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE paired_devices ADD COLUMN TokenVersion INTEGER NOT NULL DEFAULT 1;",
                cancellationToken);
        }

        if (!existingColumns.Contains("RevocationReason"))
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "ALTER TABLE paired_devices ADD COLUMN RevocationReason TEXT NULL;",
                cancellationToken);
        }

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS pairing_sessions (
                Id TEXT NOT NULL CONSTRAINT PK_pairing_sessions PRIMARY KEY,
                CodeHash TEXT NOT NULL,
                TargetRole INTEGER NOT NULL,
                Label TEXT NULL,
                CreatedByActor TEXT NOT NULL,
                CreatedByIp TEXT NULL,
                AttemptCount INTEGER NOT NULL DEFAULT 0,
                MaxAttempts INTEGER NOT NULL DEFAULT 5,
                IsUsed INTEGER NOT NULL DEFAULT 0,
                IsInvalidated INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL,
                ExpiresAtUtc TEXT NOT NULL,
                UsedAtUtc TEXT NULL,
                PairedDeviceId TEXT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_pairing_sessions_IsUsed_IsInvalidated_ExpiresAtUtc ON pairing_sessions (IsUsed, IsInvalidated, ExpiresAtUtc);",
            cancellationToken);

        // Nâng cấp an toàn cho bảng theo dõi phiên mở/tắt máy, ứng dụng đã mở và tệp tải xuống (v1.3.0)
        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS device_sessions (
                Id TEXT NOT NULL CONSTRAINT PK_device_sessions PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                BootTimeUtc TEXT NOT NULL,
                SessionStartUtc TEXT NOT NULL,
                SessionEndUtc TEXT NULL,
                LastUpdatedAtUtc TEXT NOT NULL,
                EndReason TEXT NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_device_sessions_DeviceId_SessionStartUtc ON device_sessions (DeviceId, SessionStartUtc);",
            cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS app_usages (
                Id TEXT NOT NULL CONSTRAINT PK_app_usages PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                LocalDate TEXT NOT NULL,
                ProcessName TEXT NOT NULL,
                ApplicationName TEXT NOT NULL,
                FirstOpenedAtUtc TEXT NOT NULL,
                LastActiveAtUtc TEXT NOT NULL,
                TotalSeconds REAL NOT NULL DEFAULT 0,
                LaunchCount INTEGER NOT NULL DEFAULT 1
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS IX_app_usages_DeviceId_LocalDate_ProcessName ON app_usages (DeviceId, LocalDate, ProcessName);",
            cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS download_activities (
                Id TEXT NOT NULL CONSTRAINT PK_download_activities PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                FileName TEXT NOT NULL,
                FileExtension TEXT NOT NULL,
                FileSizeBytes INTEGER NOT NULL DEFAULT 0,
                DetectedAtUtc TEXT NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_download_activities_DeviceId_DetectedAtUtc ON download_activities (DeviceId, DetectedAtUtc);",
            cancellationToken);

        // Nâng cấp an toàn cho bảng An toàn Web & Lịch sử tên miền (v1.6.0)
        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS web_visit_records (
                Id TEXT NOT NULL CONSTRAINT PK_web_visit_records PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                BrowserName TEXT NOT NULL,
                Domain TEXT NOT NULL,
                SafeUrl TEXT NOT NULL,
                PageTitle TEXT NOT NULL DEFAULT '',
                VisitCount INTEGER NOT NULL DEFAULT 1,
                VisitedAtUtc TEXT NOT NULL,
                IsFlaggedGambling INTEGER NOT NULL DEFAULT 0,
                FlagReason TEXT NULL,
                Source TEXT NOT NULL DEFAULT 'BrowserHistory'
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_web_visit_records_DeviceId_VisitedAtUtc ON web_visit_records (DeviceId, VisitedAtUtc);",
            cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS IX_web_visit_records_DeviceId_Flagged ON web_visit_records (DeviceId, IsFlaggedGambling, VisitedAtUtc);",
            cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS web_safety_policies (
                Id TEXT NOT NULL CONSTRAINT PK_web_safety_policies PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                MonitoringEnabled INTEGER NOT NULL DEFAULT 1,
                GamblingDetectionEnabled INTEGER NOT NULL DEFAULT 1,
                DnsCacheCheckEnabled INTEGER NOT NULL DEFAULT 1,
                BlockWithHostsEnabled INTEGER NOT NULL DEFAULT 0,
                CustomBlockedDomainsJson TEXT NOT NULL DEFAULT '[]',
                CustomKeywordsJson TEXT NOT NULL DEFAULT '[]',
                UpdatedAtUtc TEXT NOT NULL
            );
            """, cancellationToken);

        await dbContext.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS IX_web_safety_policies_DeviceId ON web_safety_policies (DeviceId);",
            cancellationToken);
    }

    private async Task PurgeExpiredAuditLogsAsync(CancellationToken cancellationToken)
    {
        var retentionDays = Math.Max(7, securityOptions.Value.AuditLogRetentionDays);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays);

        var expired = await dbContext.AuditLogs
            .Where(l => l.TimestampUtc < cutoff)
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
        {
            return;
        }

        dbContext.AuditLogs.RemoveRange(expired);
        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Đã dọn {Count} bản ghi nhật ký cũ quá {Days} ngày.", expired.Count, retentionDays);
    }
}
