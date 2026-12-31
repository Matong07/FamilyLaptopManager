using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Policies;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Dịch vụ An toàn Web minh bạch trên máy Client Windows 10:
/// 1) Đọc chỉ đọc bản sao tạm của tệp History / places.sqlite (Chrome, Edge, Cốc Cốc, Brave, Firefox)
///    để ghi nhận tên miền &amp; tiêu đề trang đã mở (tự cắt bỏ query string/token; KHÔNG bao giờ đụng mật khẩu/cookie).
/// 2) Quét Windows DNS Cache (ipconfig /displaydns) CHỈ cho các tên miền khớp cảnh báo web đỏ đen / danh sách chặn của Admin
///    (phát hiện được kể cả khi xóa lịch sử trình duyệt hoặc mở chế độ ẩn danh).
/// 3) Tùy chọn chặn tên miền tùy chỉnh của Admin trong tệp hosts khi có quyền ghi.
/// </summary>
public sealed partial class ClientWebSafetyMonitorService(
    INetworkService networkService,
    ILogger<ClientWebSafetyMonitorService> logger) : IAsyncDisposable
{
    private const string HostsBeginMarker = "# BEGIN FAMILY LAPTOP MANAGER WEB SAFETY";
    private const string HostsEndMarker = "# END FAMILY LAPTOP MANAGER WEB SAFETY";

    private static readonly DateTimeOffset ChromeEpochUtc = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _reportedDedup = new(StringComparer.OrdinalIgnoreCase);

    private Guid _deviceId;
    private WebSafetyPolicyDto _policy = new(
        Guid.Empty,
        MonitoringEnabled: true,
        GamblingDetectionEnabled: true,
        DnsCacheCheckEnabled: true,
        BlockWithHostsEnabled: false,
        CustomBlockedDomains: [],
        CustomKeywords: [],
        DateTimeOffset.UtcNow);

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private bool _started;

    static ClientWebSafetyMonitorService()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public event EventHandler<WebSafetyPolicyDto>? PolicyChanged;

    public WebSafetyPolicyDto CurrentPolicy => _policy;

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ValidHostnameRegex();

    public void Start(Guid deviceId)
    {
        if (deviceId == Guid.Empty) return;
        if (_started && _deviceId == deviceId) return;

        StopSync();
        _deviceId = deviceId;
        _started = true;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _pollTask = Task.Run(() => MonitorLoopAsync(token), token);

        logger.LogInformation("Đã bật dịch vụ An toàn Web minh bạch (DeviceId={DeviceId}).", deviceId);
    }

    public void ApplyPolicy(WebSafetyPolicyDto policy)
    {
        _policy = policy;
        PolicyChanged?.Invoke(this, policy);
        TrySyncHostsBlocklist(policy);
    }

    public async Task SyncPolicyAndScanNowAsync(CancellationToken token = default)
    {
        if (_deviceId == Guid.Empty) return;

        var policyResp = await networkService.GetAsync<WebSafetyPolicyDto>($"/api/web-safety/policy/{_deviceId}", token);
        if (policyResp.Success && policyResp.Data is not null)
        {
            ApplyPolicy(policyResp.Data);
        }

        if (_policy.MonitoringEnabled)
        {
            await ScanAndReportAsync(token);
        }
    }

    private async Task MonitorLoopAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            await SyncPolicyAndScanNowAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Lỗi khởi tạo đồng bộ An toàn Web: {Error}", ex.Message);
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(45));
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                await SyncPolicyAndScanNowAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Lỗi quét định kỳ An toàn Web: {Error}", ex.Message);
            }
        }
    }

    private async Task ScanAndReportAsync(CancellationToken token)
    {
        var batch = new List<WebVisitItemInputDto>();
        var lookbackCutoff = DateTimeOffset.UtcNow.AddDays(-7);

        // 1. Quét lịch sử các trình duyệt phổ biến (chỉ đọc bản sao tạm, không bao giờ đụng mật khẩu/cookie)
        foreach (var (browserName, historyFile) in DiscoverBrowserHistoryFiles())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var items = browserName.Equals("Firefox", StringComparison.OrdinalIgnoreCase)
                    ? ReadFirefoxHistorySafe(historyFile, lookbackCutoff)
                    : ReadChromiumHistorySafe(browserName, historyFile, lookbackCutoff);

                foreach (var item in items)
                {
                    var key = $"HIST|{item.BrowserName}|{item.SafeUrl}|{item.VisitedAtUtc:yyyyMMddHHmm}";
                    if (_reportedDedup.TryAdd(key, DateTimeOffset.UtcNow))
                    {
                        batch.Add(item);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug("Bỏ qua đọc lịch sử {Browser}: {Error}", browserName, ex.Message);
            }
        }

        // 2. Quét Windows DNS Cache CHỈ cho các tên miền khớp cảnh báo web đỏ đen / danh sách chặn của Admin
        if (_policy.DnsCacheCheckEnabled)
        {
            foreach (var dnsDomain in ReadWindowsDnsCacheDomains())
            {
                var eval = WebSafetyClassifier.Evaluate(
                    dnsDomain,
                    pageTitle: null,
                    gamblingDetectionEnabled: _policy.GamblingDetectionEnabled,
                    customBlockedDomains: _policy.CustomBlockedDomains,
                    customKeywords: _policy.CustomKeywords);

                if (!eval.IsFlagged)
                {
                    continue;
                }

                // Khử trùng lặp DNS cache trong cửa sổ 15 phút để tránh bắn cảnh báo lặp liên tục
                var bucket = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 900;
                var key = $"DNS|{dnsDomain}|{bucket}";
                if (_reportedDedup.TryAdd(key, DateTimeOffset.UtcNow))
                {
                    batch.Add(new WebVisitItemInputDto(
                        BrowserName: "DNS Cache (Ẩn danh / Hệ thống)",
                        Domain: dnsDomain,
                        SafeUrl: $"https://{dnsDomain}/",
                        PageTitle: eval.Reason ?? "Phát hiện truy vấn tên miền trong Windows DNS Cache",
                        VisitCount: 1,
                        VisitedAtUtc: DateTimeOffset.UtcNow,
                        Source: "DnsCache"));
                }
            }
        }

        PruneDedupCache();

        if (batch.Count == 0)
        {
            return;
        }

        // Gửi theo từng lô nhỏ tối đa 60 mục
        for (var i = 0; i < batch.Count; i += 60)
        {
            var chunk = batch.Skip(i).Take(60).ToList();
            await networkService.PostAsync<ReportWebVisitsBatchRequestDto, int>(
                "/api/web-safety/visits",
                new ReportWebVisitsBatchRequestDto(_deviceId, chunk),
                token);
        }
    }

    private static IEnumerable<(string BrowserName, string HistoryPath)> DiscoverBrowserHistoryFiles()
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var chromiumRoots = new (string Name, string UserDataDir)[]
        {
            ("Google Chrome", Path.Combine(localApp, "Google", "Chrome", "User Data")),
            ("Microsoft Edge", Path.Combine(localApp, "Microsoft", "Edge", "User Data")),
            ("Cốc Cốc", Path.Combine(localApp, "CocCoc", "Browser", "User Data")),
            ("Brave", Path.Combine(localApp, "BraveSoftware", "Brave-Browser", "User Data"))
        };

        foreach (var (name, root) in chromiumRoots)
        {
            if (!Directory.Exists(root)) continue;

            var defaultHist = Path.Combine(root, "Default", "History");
            if (File.Exists(defaultHist))
            {
                yield return (name, defaultHist);
            }

            string[] profileDirs = [];
            try { profileDirs = Directory.GetDirectories(root, "Profile *"); } catch { }
            foreach (var prof in profileDirs)
            {
                var hist = Path.Combine(prof, "History");
                if (File.Exists(hist))
                {
                    yield return (name, hist);
                }
            }
        }

        var firefoxRoot = Path.Combine(roamingApp, "Mozilla", "Firefox", "Profiles");
        if (Directory.Exists(firefoxRoot))
        {
            string[] ffProfiles = [];
            try { ffProfiles = Directory.GetDirectories(firefoxRoot); } catch { }
            foreach (var prof in ffProfiles)
            {
                var places = Path.Combine(prof, "places.sqlite");
                if (File.Exists(places))
                {
                    yield return ("Firefox", places);
                }
            }
        }
    }

    private static List<WebVisitItemInputDto> ReadChromiumHistorySafe(
        string browserName,
        string sourceHistoryFile,
        DateTimeOffset cutoffUtc)
    {
        var results = new List<WebVisitItemInputDto>();
        var tempFile = CopyDatabaseToTemp(sourceHistoryFile);
        if (tempFile is null) return results;

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT url, title, visit_count, last_visit_time
                FROM urls
                WHERE last_visit_time > 0
                ORDER BY last_visit_time DESC
                LIMIT 45;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rawUrl = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var count = reader.IsDBNull(2) ? 1 : Math.Max(1, reader.GetInt32(2));
                var chromeMicros = reader.IsDBNull(3) ? 0L : reader.GetInt64(3);

                if (chromeMicros <= 0) continue;
                DateTimeOffset visitedUtc;
                try
                {
                    visitedUtc = ChromeEpochUtc.AddTicks(chromeMicros * 10L);
                }
                catch
                {
                    continue;
                }

                if (visitedUtc < cutoffUtc) continue;

                var domain = WebSafetyClassifier.ExtractDomain(rawUrl);
                if (string.IsNullOrWhiteSpace(domain) || domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)) continue;

                var safeUrl = WebSafetyClassifier.SanitizeUrlForPrivacy(rawUrl);
                if (string.IsNullOrWhiteSpace(safeUrl)) continue;

                results.Add(new WebVisitItemInputDto(browserName, domain, safeUrl, title, count, visitedUtc, "BrowserHistory"));
            }
        }
        finally
        {
            TryDeleteTempFile(tempFile);
        }

        return results;
    }

    private static List<WebVisitItemInputDto> ReadFirefoxHistorySafe(
        string sourcePlacesFile,
        DateTimeOffset cutoffUtc)
    {
        var results = new List<WebVisitItemInputDto>();
        var tempFile = CopyDatabaseToTemp(sourcePlacesFile);
        if (tempFile is null) return results;

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT url, title, visit_count, last_visit_date
                FROM moz_places
                WHERE last_visit_date IS NOT NULL AND last_visit_date > 0
                ORDER BY last_visit_date DESC
                LIMIT 45;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rawUrl = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var count = reader.IsDBNull(2) ? 1 : Math.Max(1, reader.GetInt32(2));
                var unixMicros = reader.IsDBNull(3) ? 0L : reader.GetInt64(3);

                if (unixMicros <= 0) continue;
                DateTimeOffset visitedUtc;
                try
                {
                    visitedUtc = DateTimeOffset.FromUnixTimeMilliseconds(unixMicros / 1000L);
                }
                catch
                {
                    continue;
                }

                if (visitedUtc < cutoffUtc) continue;

                var domain = WebSafetyClassifier.ExtractDomain(rawUrl);
                if (string.IsNullOrWhiteSpace(domain) || domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)) continue;

                var safeUrl = WebSafetyClassifier.SanitizeUrlForPrivacy(rawUrl);
                if (string.IsNullOrWhiteSpace(safeUrl)) continue;

                results.Add(new WebVisitItemInputDto("Firefox", domain, safeUrl, title, count, visitedUtc, "BrowserHistory"));
            }
        }
        finally
        {
            TryDeleteTempFile(tempFile);
        }

        return results;
    }

    private static string? CopyDatabaseToTemp(string sourcePath)
    {
        try
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"flm-webhist-{Guid.NewGuid():N}.db");
            using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
            return tempPath;
        }
        catch
        {
            return null;
        }
    }

    private static void TryDeleteTempFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static HashSet<string> ReadWindowsDnsCacheDomains()
    {
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return domains;

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ipconfig.exe",
                    Arguments = "/displaydns",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(4000);

            var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                // Dòng tiêu đề trước dấu "--------" luôn là tên miền DNS thuần (độc lập ngôn ngữ Windows)
                if (line.StartsWith("----", StringComparison.Ordinal) && i > 0)
                {
                    var candidate = WebSafetyClassifier.NormalizeDomain(lines[i - 1].Trim());
                    if (ValidHostnameRegex().IsMatch(candidate))
                    {
                        domains.Add(candidate);
                    }
                    continue;
                }

                // Bổ sung phân tích dòng "Record Name . . . . . : domain"
                var colonIdx = line.IndexOf(':');
                if (colonIdx > 0 && colonIdx + 1 < line.Length)
                {
                    var candidate = WebSafetyClassifier.NormalizeDomain(line[(colonIdx + 1)..].Trim());
                    if (ValidHostnameRegex().IsMatch(candidate))
                    {
                        domains.Add(candidate);
                    }
                }
            }
        }
        catch
        {
            // Không chặn luồng chính nếu DNS client service đang tắt.
        }

        return domains;
    }

    private void TrySyncHostsBlocklist(WebSafetyPolicyDto policy)
    {
        if (!OperatingSystem.IsWindows()) return;

        var hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
        if (!File.Exists(hostsPath)) return;

        try
        {
            var existingLines = File.ReadAllLines(hostsPath, Encoding.UTF8);
            var cleaned = new List<string>(existingLines.Length);
            var insideBlock = false;

            foreach (var line in existingLines)
            {
                if (line.Trim().Equals(HostsBeginMarker, StringComparison.Ordinal))
                {
                    insideBlock = true;
                    continue;
                }
                if (line.Trim().Equals(HostsEndMarker, StringComparison.Ordinal))
                {
                    insideBlock = false;
                    continue;
                }
                if (!insideBlock)
                {
                    cleaned.Add(line);
                }
            }

            if (policy.BlockWithHostsEnabled && policy.CustomBlockedDomains.Count > 0)
            {
                cleaned.Add(HostsBeginMarker);
                foreach (var raw in policy.CustomBlockedDomains)
                {
                    var d = WebSafetyClassifier.NormalizeDomain(raw);
                    if (!ValidHostnameRegex().IsMatch(d)) continue;
                    cleaned.Add($"0.0.0.0 {d}");
                    cleaned.Add($"0.0.0.0 www.{d}");
                }
                cleaned.Add(HostsEndMarker);
            }

            // Chỉ ghi lại nếu có thay đổi để tránh chạm tệp hệ thống không cần thiết
            var newContent = string.Join(Environment.NewLine, cleaned) + Environment.NewLine;
            var oldContent = string.Join(Environment.NewLine, existingLines) + Environment.NewLine;
            if (!string.Equals(newContent, oldContent, StringComparison.Ordinal))
            {
                File.WriteAllText(hostsPath, newContent, Encoding.UTF8);
                logger.LogInformation("Đã đồng bộ {Count} tên miền hạn chế vào tệp hosts.", policy.CustomBlockedDomains.Count);
            }
        }
        catch (UnauthorizedAccessException)
        {
            logger.LogDebug("Không có quyền Administrator để cập nhật tệp hosts — vẫn duy trì cảnh báo An toàn Web bình thường.");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Không thể cập nhật tệp hosts: {Error}", ex.Message);
        }
    }

    private void PruneDedupCache()
    {
        if (_reportedDedup.Count <= 2000) return;
        var expire = DateTimeOffset.UtcNow.AddHours(-6);
        foreach (var kv in _reportedDedup)
        {
            if (kv.Value < expire)
            {
                _reportedDedup.TryRemove(kv.Key, out _);
            }
        }
    }

    private void StopSync()
    {
        if (!_started) return;
        _started = false;
        if (_cts is not null)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _cts = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopSync();
        if (_pollTask is not null)
        {
            try { await _pollTask; } catch { }
            _pollTask = null;
        }
    }
}
