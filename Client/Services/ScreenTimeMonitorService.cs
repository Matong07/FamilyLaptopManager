using System.IO;
using System.Text.Json;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Policies;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Theo dõi thời gian sử dụng thực tế trong ngày trên máy Client Windows 10.
/// Tự đặt lại khi qua ngày mới, phát cảnh báo trước khi hết giờ (cho người dùng thời gian lưu công việc),
/// và tuyệt đối không tắt ngang ứng dụng gây mất dữ liệu.
/// </summary>
public sealed class ScreenTimeMonitorService : IAsyncDisposable
{
    private readonly string _usageFilePath;
    private readonly object _stateLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private Guid _deviceId;
    private ScreenTimePolicyDto? _currentPolicy;
    private DailyUsageState _usageState;
    private bool _warningNotifiedForCurrentPolicy;
    private bool _limitNotifiedForCurrentPolicy;

    public ScreenTimeMonitorService(string? directoryOverride = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager")
            : directoryOverride;

        Directory.CreateDirectory(dir);
        _usageFilePath = Path.Combine(dir, "screen_time_usage.json");
        _usageState = LoadUsageState();
    }

    public ScreenTimeUsageStatusDto? LatestStatus { get; private set; }

    public event EventHandler<ScreenTimeUsageStatusDto>? StatusChanged;
    public event EventHandler<ScreenTimeUsageStatusDto>? WarningTriggered;
    public event EventHandler<ScreenTimeUsageStatusDto>? LimitReachedTriggered;

    public void Start(Guid deviceId, ScreenTimePolicyDto? initialPolicy)
    {
        lock (_stateLock)
        {
            _deviceId = deviceId;
            _currentPolicy = initialPolicy;
            _warningNotifiedForCurrentPolicy = false;
            _limitNotifiedForCurrentPolicy = false;
        }

        EvaluateAndNotify(incrementMinute: false);

        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await timer.WaitForNextTickAsync(token))
            {
                EvaluateAndNotify(incrementMinute: true);
            }
        }, token);
    }

    public void UpdatePolicy(Guid deviceId, ScreenTimePolicyDto? policy)
    {
        lock (_stateLock)
        {
            _deviceId = deviceId;
            _currentPolicy = policy;
            _warningNotifiedForCurrentPolicy = false;
            _limitNotifiedForCurrentPolicy = false;
        }

        EvaluateAndNotify(incrementMinute: false);
    }

    private void EvaluateAndNotify(bool incrementMinute)
    {
        ScreenTimeUsageStatusDto status;
        bool fireWarning = false;
        bool fireLimit = false;

        lock (_stateLock)
        {
            var nowLocal = DateTimeOffset.Now;
            var today = nowLocal.ToString("yyyy-MM-dd");

            if (!string.Equals(_usageState.LocalDate, today, StringComparison.Ordinal))
            {
                _usageState = new DailyUsageState { LocalDate = today, UsedMinutes = 0 };
                _warningNotifiedForCurrentPolicy = false;
                _limitNotifiedForCurrentPolicy = false;
            }

            if (incrementMinute)
            {
                _usageState.UsedMinutes++;
            }

            SaveUsageState(_usageState);

            status = ScreenTimePolicyEvaluator.Evaluate(_deviceId, _currentPolicy, _usageState.UsedMinutes, nowLocal);
            LatestStatus = status;

            if (status.IsWarningActive && !_warningNotifiedForCurrentPolicy)
            {
                _warningNotifiedForCurrentPolicy = true;
                fireWarning = true;
            }

            if (status.IsLimitReached && !_limitNotifiedForCurrentPolicy)
            {
                _limitNotifiedForCurrentPolicy = true;
                fireLimit = true;
            }
        }

        StatusChanged?.Invoke(this, status);
        if (fireWarning) WarningTriggered?.Invoke(this, status);
        if (fireLimit) LimitReachedTriggered?.Invoke(this, status);
    }

    private DailyUsageState LoadUsageState()
    {
        var today = DateTimeOffset.Now.ToString("yyyy-MM-dd");
        if (!File.Exists(_usageFilePath))
        {
            return new DailyUsageState { LocalDate = today, UsedMinutes = 0 };
        }

        try
        {
            var json = File.ReadAllText(_usageFilePath);
            var loaded = JsonSerializer.Deserialize<DailyUsageState>(json);
            if (loaded is not null && string.Equals(loaded.LocalDate, today, StringComparison.Ordinal))
            {
                return loaded;
            }
        }
        catch
        {
            // Bỏ qua tệp hỏng, khởi tạo lại cho ngày hôm nay.
        }

        return new DailyUsageState { LocalDate = today, UsedMinutes = 0 };
    }

    private void SaveUsageState(DailyUsageState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state);
            File.WriteAllText(_usageFilePath, json);
        }
        catch
        {
            // Không làm gián đoạn ứng dụng nếu ghi tệp thất bại.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            if (_loopTask is not null)
            {
                try { await _loopTask; } catch (OperationCanceledException) { }
            }
            _cts.Dispose();
            _cts = null;
        }
    }

    private sealed class DailyUsageState
    {
        public string LocalDate { get; set; } = string.Empty;
        public int UsedMinutes { get; set; }
    }
}
