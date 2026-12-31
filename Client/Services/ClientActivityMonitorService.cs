using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Ghi nhận minh bạch hoạt động thiết bị trên máy Client Windows 10:
/// - Thời điểm mở máy / bắt đầu phiên / tắt máy / đăng xuất và thời lượng sử dụng
/// - Tên các ứng dụng desktop đang mở (chỉ lưu tên tiến trình &amp; tên ứng dụng, không ghi phím bấm hay nội dung riêng tư)
/// - Metadata tệp tải xuống trong thư mục Downloads (tên tệp, phần mở rộng, dung lượng, thời điểm)
/// </summary>
public sealed class ClientActivityMonitorService(
    INetworkService networkService,
    ILogger<ClientActivityMonitorService> logger) : IAsyncDisposable
{
    private static readonly HashSet<string> IgnoredTempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".crdownload", ".part", ".partial", ".download"
    };

    private readonly ConcurrentDictionary<string, DateTimeOffset> _recentDownloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _previouslyRunningApps = new(StringComparer.OrdinalIgnoreCase);

    private Guid _deviceId;
    private Guid _sessionId;
    private DateTimeOffset _bootTimeUtc;
    private DateTimeOffset _sessionStartUtc;
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private FileSystemWatcher? _downloadsWatcher;
    private bool _started;

    public void Start(Guid deviceId)
    {
        if (deviceId == Guid.Empty) return;

        if (_started && _deviceId == deviceId)
        {
            return;
        }

        StopSync("RestartMonitor");

        _deviceId = deviceId;
        _sessionId = Guid.NewGuid();
        _sessionStartUtc = DateTimeOffset.UtcNow;
        _bootTimeUtc = _sessionStartUtc - TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64));
        _started = true;

        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        StartDownloadsWatcher();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _pollTask = Task.Run(() => MonitorLoopAsync(token), token);

        _ = ReportSessionAsync(sessionEndUtc: null, endReason: "Running");
        logger.LogInformation("Đã bật theo dõi hoạt động thiết bị minh bạch (Session={SessionId}, Boot={BootUtc}).",
            _sessionId, _bootTimeUtc);
    }

    public async Task RecordShutdownOrExitAsync(string endReason)
    {
        if (!_started || _deviceId == Guid.Empty) return;
        await ReportSessionAsync(DateTimeOffset.UtcNow, endReason);
    }

    private async Task MonitorLoopAsync(CancellationToken token)
    {
        const int pollSeconds = 20;
        var tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(pollSeconds));

        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                tick++;
                await SampleOpenApplicationsAsync(pollSeconds, token);

                // Mỗi 60 giây cập nhật phiên đang hoạt động để không mất dữ liệu thời lượng nếu cúp điện đột ngột
                if (tick % 3 == 0)
                {
                    await ReportSessionAsync(sessionEndUtc: null, endReason: "Running", token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Lỗi ghi nhận hoạt động định kỳ: {Error}", ex.Message);
            }
        }
    }

    private async Task SampleOpenApplicationsAsync(int intervalSeconds, CancellationToken token)
    {
        var currentApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero)
                {
                    continue;
                }

                var procName = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(procName) ||
                    procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                    procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!currentApps.ContainsKey(procName))
                {
                    var displayName = ResolveSafeApplicationName(proc, procName);
                    currentApps[procName] = displayName;
                }
            }
            catch
            {
                // Tiến trình hệ thống hoặc đã thoát — bỏ qua an toàn.
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (currentApps.Count == 0)
        {
            _previouslyRunningApps.Clear();
            return;
        }

        var samples = currentApps.Select(kv => new ActiveAppSampleDto(
            kv.Key,
            kv.Value,
            IsNewLaunch: !_previouslyRunningApps.Contains(kv.Key))).ToList();

        _previouslyRunningApps.Clear();
        foreach (var key in currentApps.Keys)
        {
            _previouslyRunningApps.Add(key);
        }

        var batch = new ReportAppUsageBatchRequestDto(
            _deviceId,
            DateTimeOffset.Now.ToString("yyyy-MM-dd"),
            intervalSeconds,
            samples);

        await networkService.PostAsync<ReportAppUsageBatchRequestDto, int>("/api/activity/apps", batch, token);
    }

    private static string ResolveSafeApplicationName(Process proc, string fallbackProcessName)
    {
        try
        {
            var desc = proc.MainModule?.FileVersionInfo.FileDescription;
            if (!string.IsNullOrWhiteSpace(desc))
            {
                return desc.Trim();
            }
        }
        catch
        {
            // Một số tiến trình không cho đọc MainModule khi thiếu quyền elevated — dùng ProcessName là đủ.
        }

        return fallbackProcessName;
    }

    private void StartDownloadsWatcher()
    {
        try
        {
            var downloadsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");

            if (!Directory.Exists(downloadsPath))
            {
                return;
            }

            _downloadsWatcher = new FileSystemWatcher(downloadsPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };

            _downloadsWatcher.Created += (_, e) => HandleDownloadFileEvent(e.FullPath);
            _downloadsWatcher.Renamed += (_, e) => HandleDownloadFileEvent(e.FullPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Không thể theo dõi thư mục Downloads: {Error}", ex.Message);
        }
    }

    private void HandleDownloadFileEvent(string fullPath)
    {
        try
        {
            var fileName = Path.GetFileName(fullPath);
            var ext = Path.GetExtension(fullPath);
            if (string.IsNullOrWhiteSpace(fileName) || IgnoredTempExtensions.Contains(ext))
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (_recentDownloads.TryGetValue(fileName, out var lastSeen) && (now - lastSeen).TotalSeconds < 5)
            {
                return;
            }
            _recentDownloads[fileName] = now;

            _ = Task.Run(async () =>
            {
                await Task.Delay(1200); // Chờ trình duyệt ghi xong dung lượng ban đầu
                long size = 0;
                try
                {
                    if (File.Exists(fullPath))
                    {
                        size = new FileInfo(fullPath).Length;
                    }
                }
                catch { }

                var dto = new ReportDownloadRequestDto(_deviceId, fileName, ext, size, DateTimeOffset.UtcNow);
                await networkService.PostAsync<ReportDownloadRequestDto, DownloadActivityRecordDto>("/api/activity/downloads", dto);
            });
        }
        catch
        {
            // Bỏ qua lỗi đọc metadata tệp tạm.
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        var reason = e.Reason == SessionEndReasons.SystemShutdown ? "SystemShutdown" : "UserLogoff";
        ReportSessionAsync(DateTimeOffset.UtcNow, reason).GetAwaiter().GetResult();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _ = ReportSessionAsync(sessionEndUtc: null, endReason: "Locked");
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _ = ReportSessionAsync(sessionEndUtc: null, endReason: "Running");
        }
    }

    private async Task ReportSessionAsync(DateTimeOffset? sessionEndUtc, string endReason, CancellationToken token = default)
    {
        if (_deviceId == Guid.Empty) return;

        var req = new ReportSessionEventRequestDto(
            _deviceId,
            _sessionId,
            _bootTimeUtc,
            _sessionStartUtc,
            sessionEndUtc,
            endReason);

        await networkService.PostAsync<ReportSessionEventRequestDto, DeviceSessionRecordDto>("/api/activity/session", req, token);
    }

    private void StopSync(string endReason)
    {
        if (!_started) return;
        _started = false;

        SystemEvents.SessionEnding -= OnSessionEnding;
        SystemEvents.SessionSwitch -= OnSessionSwitch;

        if (_downloadsWatcher is not null)
        {
            _downloadsWatcher.EnableRaisingEvents = false;
            _downloadsWatcher.Dispose();
            _downloadsWatcher = null;
        }

        if (_cts is not null)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _cts = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_started)
        {
            try { await RecordShutdownOrExitAsync("AppExit"); } catch { }
        }

        StopSync("AppExit");
        if (_pollTask is not null)
        {
            try { await _pollTask; } catch { }
            _pollTask = null;
        }
    }
}
