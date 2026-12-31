using FamilyLaptopManager.Server.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FamilyLaptopManager.Server.Database;

/// <summary>
/// EF Core DbContext sử dụng SQLite để lưu thiết bị, chính sách, thông báo, hỗ trợ và nhật ký quản trị.
/// </summary>
public sealed class FamilyManagerDbContext(DbContextOptions<FamilyManagerDbContext> options) : DbContext(options)
{
    public DbSet<PairedDevice> PairedDevices => Set<PairedDevice>();
    public DbSet<DeviceTelemetryRecord> TelemetryRecords => Set<DeviceTelemetryRecord>();
    public DbSet<ScreenTimePolicy> ScreenTimePolicies => Set<ScreenTimePolicy>();
    public DbSet<AppPolicyRule> AppPolicies => Set<AppPolicyRule>();
    public DbSet<NotificationMessage> Notifications => Set<NotificationMessage>();
    public DbSet<SupportRequest> SupportRequests => Set<SupportRequest>();
    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();
    public DbSet<PairingSession> PairingSessions => Set<PairingSession>();
    public DbSet<DeviceSessionRecord> DeviceSessions => Set<DeviceSessionRecord>();
    public DbSet<AppUsageRecord> AppUsages => Set<AppUsageRecord>();
    public DbSet<DownloadActivityRecord> DownloadActivities => Set<DownloadActivityRecord>();
    public DbSet<WebVisitRecord> WebVisitRecords => Set<WebVisitRecord>();
    public DbSet<WebSafetyPolicy> WebSafetyPolicies => Set<WebSafetyPolicy>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite không hỗ trợ so sánh/sắp xếp DateTimeOffset trực tiếp trong SQL.
        // Lưu chuẩn hóa UTC dạng ISO-8601 ("O") để so sánh >, < và ORDER BY chính xác tuyệt đối.
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<UtcDateTimeOffsetToStringConverter>();
        configurationBuilder.Properties<DateTimeOffset?>()
            .HaveConversion<NullableUtcDateTimeOffsetToStringConverter>();
    }

    private sealed class UtcDateTimeOffsetToStringConverter()
        : ValueConverter<DateTimeOffset, string>(
            v => v.ToUniversalTime().ToString("O"),
            v => DateTimeOffset.Parse(v).ToUniversalTime());

    private sealed class NullableUtcDateTimeOffsetToStringConverter()
        : ValueConverter<DateTimeOffset?, string?>(
            v => v.HasValue ? v.Value.ToUniversalTime().ToString("O") : null,
            v => string.IsNullOrEmpty(v) ? null : DateTimeOffset.Parse(v).ToUniversalTime());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<PairedDevice>(entity =>
        {
            entity.ToTable("paired_devices");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DeviceName).HasMaxLength(128).IsRequired();
            entity.Property(e => e.WindowsUserName).HasMaxLength(128);
            entity.Property(e => e.OperatingSystem).HasMaxLength(200);
            entity.Property(e => e.LastKnownVpnIp).HasMaxLength(64);
            entity.Property(e => e.TokenHash).HasMaxLength(256);
            entity.Property(e => e.TokenVersion).HasDefaultValue(1);
            entity.Property(e => e.RevocationReason).HasMaxLength(500);
            entity.Property(e => e.CertificateThumbprint).HasMaxLength(128);
            entity.HasIndex(e => new { e.Role, e.IsPaired, e.IsRevoked });
            entity.HasIndex(e => e.LastKnownVpnIp);
        });

        modelBuilder.Entity<DeviceTelemetryRecord>(entity =>
        {
            entity.ToTable("telemetry_records");
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Device)
                .WithMany(d => d.TelemetryRecords)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.DeviceId, e.CapturedAtUtc });
        });

        modelBuilder.Entity<ScreenTimePolicy>(entity =>
        {
            entity.ToTable("screen_time_policies");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ScheduleRulesJson).IsRequired();
            entity.HasOne(e => e.Device)
                .WithMany(d => d.ScreenTimePolicies)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.DeviceId).IsUnique();
        });

        modelBuilder.Entity<AppPolicyRule>(entity =>
        {
            entity.ToTable("app_policies");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ApplicationName).HasMaxLength(256).IsRequired();
            entity.Property(e => e.Publisher).HasMaxLength(256);
            entity.Property(e => e.InstallLocation).HasMaxLength(512);
            entity.HasOne(e => e.Device)
                .WithMany(d => d.AppPolicies)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.DeviceId, e.ApplicationName });
        });

        modelBuilder.Entity<NotificationMessage>(entity =>
        {
            entity.ToTable("notifications");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Message).HasMaxLength(2000).IsRequired();
            entity.Property(e => e.SenderName).HasMaxLength(128).IsRequired();
            entity.HasOne(e => e.TargetDevice)
                .WithMany(d => d.Notifications)
                .HasForeignKey(e => e.TargetDeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.TargetDeviceId, e.CreatedAtUtc });
        });

        modelBuilder.Entity<SupportRequest>(entity =>
        {
            entity.ToTable("support_requests");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Subject).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(4000).IsRequired();
            entity.HasOne(e => e.Device)
                .WithMany(d => d.SupportRequests)
                .HasForeignKey(e => e.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.DeviceId, e.Status, e.CreatedAtUtc });
        });

        modelBuilder.Entity<AuditLogEntry>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ActorName).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Summary).HasMaxLength(500).IsRequired();
            entity.Property(e => e.Details).HasMaxLength(4000);
            entity.Property(e => e.SourceIp).HasMaxLength(64);
            entity.HasIndex(e => e.TimestampUtc);
            entity.HasIndex(e => new { e.EventType, e.Status });
        });

        modelBuilder.Entity<PairingSession>(entity =>
        {
            entity.ToTable("pairing_sessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.CodeHash).HasMaxLength(256).IsRequired();
            entity.Property(e => e.Label).HasMaxLength(128);
            entity.Property(e => e.CreatedByActor).HasMaxLength(128).IsRequired();
            entity.Property(e => e.CreatedByIp).HasMaxLength(64);
            entity.HasIndex(e => new { e.IsUsed, e.IsInvalidated, e.ExpiresAtUtc });
        });

        modelBuilder.Entity<DeviceSessionRecord>(entity =>
        {
            entity.ToTable("device_sessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EndReason).HasMaxLength(64).IsRequired();
            entity.HasIndex(e => new { e.DeviceId, e.SessionStartUtc });
        });

        modelBuilder.Entity<AppUsageRecord>(entity =>
        {
            entity.ToTable("app_usages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.LocalDate).HasMaxLength(16).IsRequired();
            entity.Property(e => e.ProcessName).HasMaxLength(128).IsRequired();
            entity.Property(e => e.ApplicationName).HasMaxLength(256).IsRequired();
            entity.HasIndex(e => new { e.DeviceId, e.LocalDate, e.ProcessName }).IsUnique();
        });

        modelBuilder.Entity<DownloadActivityRecord>(entity =>
        {
            entity.ToTable("download_activities");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FileName).HasMaxLength(260).IsRequired();
            entity.Property(e => e.FileExtension).HasMaxLength(32);
            entity.HasIndex(e => new { e.DeviceId, e.DetectedAtUtc });
        });

        modelBuilder.Entity<WebVisitRecord>(entity =>
        {
            entity.ToTable("web_visit_records");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.BrowserName).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Domain).HasMaxLength(255).IsRequired();
            entity.Property(e => e.SafeUrl).HasMaxLength(512).IsRequired();
            entity.Property(e => e.PageTitle).HasMaxLength(300);
            entity.Property(e => e.FlagReason).HasMaxLength(300);
            entity.Property(e => e.Source).HasMaxLength(32).IsRequired();
            entity.HasIndex(e => new { e.DeviceId, e.VisitedAtUtc });
            entity.HasIndex(e => new { e.DeviceId, e.IsFlaggedGambling, e.VisitedAtUtc });
        });

        modelBuilder.Entity<WebSafetyPolicy>(entity =>
        {
            entity.ToTable("web_safety_policies");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.CustomBlockedDomainsJson).HasMaxLength(8000).IsRequired();
            entity.Property(e => e.CustomKeywordsJson).HasMaxLength(4000).IsRequired();
            entity.HasIndex(e => e.DeviceId).IsUnique();
        });

        modelBuilder.Entity<AppSetting>(entity =>
        {
            entity.ToTable("app_settings");
            entity.HasKey(e => e.Key);
            entity.Property(e => e.Key).HasMaxLength(128);
            entity.Property(e => e.Value).HasMaxLength(2000).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
        });
    }
}
