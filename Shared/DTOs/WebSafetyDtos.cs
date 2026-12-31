namespace FamilyLaptopManager.Shared.DTOs;

public sealed record WebVisitItemInputDto(
    string BrowserName,
    string Domain,
    string SafeUrl,
    string PageTitle,
    int VisitCount,
    DateTimeOffset VisitedAtUtc,
    string Source = "BrowserHistory");

public sealed record ReportWebVisitsBatchRequestDto(
    Guid DeviceId,
    IReadOnlyList<WebVisitItemInputDto> Visits);

public sealed record WebVisitRecordDto(
    Guid Id,
    Guid DeviceId,
    string BrowserName,
    string Domain,
    string SafeUrl,
    string PageTitle,
    int VisitCount,
    DateTimeOffset VisitedAtUtc,
    bool IsFlaggedGambling,
    string? FlagReason,
    string Source);

public sealed record WebSafetyPolicyDto(
    Guid DeviceId,
    bool MonitoringEnabled,
    bool GamblingDetectionEnabled,
    bool DnsCacheCheckEnabled,
    bool BlockWithHostsEnabled,
    IReadOnlyList<string> CustomBlockedDomains,
    IReadOnlyList<string> CustomKeywords,
    DateTimeOffset UpdatedAtUtc);

public sealed record UpdateWebSafetyPolicyRequestDto(
    bool MonitoringEnabled,
    bool GamblingDetectionEnabled,
    bool DnsCacheCheckEnabled,
    bool BlockWithHostsEnabled,
    IReadOnlyList<string> CustomBlockedDomains,
    IReadOnlyList<string> CustomKeywords);

public sealed record WebSafetySummaryDto(
    Guid DeviceId,
    int DaysWindow,
    int TotalVisits,
    int GamblingAlertCount,
    int UniqueDomainsCount,
    IReadOnlyList<WebVisitRecordDto> GamblingAlerts,
    IReadOnlyList<WebVisitRecordDto> RecentVisits);

public sealed record WebSafetyAlertEventDto(
    Guid DeviceId,
    string Domain,
    string BrowserName,
    string Source,
    string FlagReason,
    DateTimeOffset DetectedAtUtc);
