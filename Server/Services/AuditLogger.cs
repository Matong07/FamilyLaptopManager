using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Models;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Logging;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Triển khai nhật ký quản trị lưu bền vững vào SQLite và ghi song song ra structured logger.
/// Tự động loại bỏ dữ liệu nhạy cảm trước khi lưu.
/// </summary>
public sealed class AuditLogger(
    FamilyManagerDbContext dbContext,
    ILogger<AuditLogger> logger) : IAuditLogger
{
    public async Task LogAsync(
        AuditEventType eventType,
        AuditStatus status,
        string actorName,
        string summary,
        Guid? deviceId = null,
        string? details = null,
        string? sourceIp = null,
        CancellationToken cancellationToken = default)
    {
        var safeSummary = SensitiveDataRedactor.Redact(summary);
        var safeDetails = details is null ? null : SensitiveDataRedactor.Redact(details);

        var entry = new AuditLogEntry
        {
            EventType = eventType,
            Status = status,
            ActorName = string.IsNullOrWhiteSpace(actorName) ? "System" : actorName.Trim(),
            DeviceId = deviceId,
            Summary = safeSummary,
            Details = safeDetails,
            SourceIp = sourceIp,
            TimestampUtc = DateTimeOffset.UtcNow
        };

        dbContext.AuditLogs.Add(entry);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Audit [{EventType}] ({Status}) Actor={Actor} DeviceId={DeviceId} SourceIp={SourceIp} Summary={Summary}",
            entry.EventType, entry.Status, entry.ActorName, entry.DeviceId, entry.SourceIp, entry.Summary);
    }
}
