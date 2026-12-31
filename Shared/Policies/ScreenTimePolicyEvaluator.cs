using FamilyLaptopManager.Shared.DTOs;

namespace FamilyLaptopManager.Shared.Policies;

/// <summary>
/// Bộ đánh giá chính sách Screen Time thuần túy (deterministic) dùng trên Client và Unit Tests.
/// Tính thời gian còn lại, trạng thái cảnh báo trước khi hết giờ và khung giờ học tập/giải trí theo ngày trong tuần.
/// </summary>
public static class ScreenTimePolicyEvaluator
{
    public static ScreenTimeUsageStatusDto Evaluate(
        Guid deviceId,
        ScreenTimePolicyDto? policy,
        int usedMinutesToday,
        DateTimeOffset nowLocal)
    {
        var safeUsed = Math.Max(0, usedMinutesToday);
        var localDate = nowLocal.ToString("yyyy-MM-dd");

        if (policy is null || !policy.IsEnabled)
        {
            return new ScreenTimeUsageStatusDto(
                deviceId, localDate, safeUsed,
                DailyLimitMinutes: policy?.DailyLimitMinutes ?? 0,
                RemainingMinutes: int.MaxValue,
                IsPolicyEnabled: false,
                IsPaused: false,
                IsWarningActive: false,
                IsLimitReached: false,
                ActiveScheduleLabel: null,
                UpdatedAtUtc: nowLocal.ToUniversalTime());
        }

        var isPausedActive = policy.IsPaused &&
            (!policy.PausedUntilUtc.HasValue || policy.PausedUntilUtc.Value > nowLocal.ToUniversalTime());

        var activeRule = FindActiveRule(policy.Rules, nowLocal.DayOfWeek, TimeOnly.FromDateTime(nowLocal.DateTime));
        var activeLabel = activeRule is null
            ? null
            : $"{activeRule.Label} ({activeRule.StartTime:HH:mm}–{activeRule.EndTime:HH:mm})";

        var remaining = Math.Max(0, policy.DailyLimitMinutes - safeUsed);
        var isLimitReached = !isPausedActive && remaining == 0;
        var isWarningActive = !isPausedActive && !isLimitReached && remaining <= policy.WarningBeforeMinutes;

        return new ScreenTimeUsageStatusDto(
            deviceId,
            localDate,
            safeUsed,
            policy.DailyLimitMinutes,
            remaining,
            IsPolicyEnabled: true,
            IsPaused: isPausedActive,
            IsWarningActive: isWarningActive,
            IsLimitReached: isLimitReached,
            ActiveScheduleLabel: activeLabel,
            UpdatedAtUtc: nowLocal.ToUniversalTime());
    }

    public static DailyScheduleRuleDto? FindActiveRule(
        IReadOnlyList<DailyScheduleRuleDto>? rules,
        DayOfWeek dayOfWeek,
        TimeOnly localTime)
    {
        if (rules is null || rules.Count == 0)
        {
            return null;
        }

        return rules.FirstOrDefault(r =>
            r.DayOfWeek == dayOfWeek &&
            localTime >= r.StartTime &&
            localTime <= r.EndTime);
    }
}
