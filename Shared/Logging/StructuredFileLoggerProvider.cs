using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Shared.Logging;

/// <summary>
/// Provider ghi log có cấu trúc dạng JSON Lines (.jsonl), tự động xoay vòng theo dung lượng
/// và ẩn dữ liệu nhạy cảm bằng <see cref="SensitiveDataRedactor"/>.
/// </summary>
public sealed class StructuredFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly string _filePrefix;
    private readonly long _maxBytes;
    private readonly int _retainedFiles;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, StructuredFileLogger> _loggers = new();
    private bool _disposed;

    public StructuredFileLoggerProvider(
        string logDirectory,
        string filePrefix = "flm",
        int maxFileSizeMb = 10,
        int retainedFileCount = 14)
    {
        _logDirectory = Path.IsPathRooted(logDirectory)
            ? logDirectory
            : Path.Combine(AppContext.BaseDirectory, logDirectory);
        _filePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "flm" : filePrefix.Trim();
        _maxBytes = Math.Max(1, maxFileSizeMb) * 1024L * 1024L;
        _retainedFiles = Math.Max(1, retainedFileCount);

        Directory.CreateDirectory(_logDirectory);
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new StructuredFileLogger(name, WriteLine));

    private void WriteLine(string jsonLine)
    {
        if (_disposed)
        {
            return;
        }

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var currentPath = Path.Combine(_logDirectory, $"{_filePrefix}-{DateTime.UtcNow:yyyyMMdd}.jsonl");
                var info = new FileInfo(currentPath);
                if (info.Exists && info.Length >= _maxBytes)
                {
                    var rotatedName = $"{_filePrefix}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.jsonl";
                    File.Move(currentPath, Path.Combine(_logDirectory, rotatedName), overwrite: false);
                    CleanupOldFiles();
                }

                File.AppendAllText(currentPath, jsonLine + Environment.NewLine);
            }
            catch
            {
                // Không làm sập ứng dụng chỉ vì lỗi ghi log tệp.
            }
        }
    }

    private void CleanupOldFiles()
    {
        var files = new DirectoryInfo(_logDirectory)
            .GetFiles($"{_filePrefix}-*.jsonl")
            .OrderByDescending(f => f.CreationTimeUtc)
            .Skip(_retainedFiles)
            .ToList();

        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch
            {
                // Bỏ qua nếu tệp đang bị khóa.
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _loggers.Clear();
    }

    private sealed class StructuredFileLogger(string categoryName, Action<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = SensitiveDataRedactor.Redact(formatter(state, exception));
            var entry = new
            {
                timestampUtc = DateTimeOffset.UtcNow,
                level = logLevel.ToString(),
                category = categoryName,
                eventId = eventId.Id,
                message,
                exception = exception is null ? null : SensitiveDataRedactor.Redact(exception.ToString())
            };

            sink(JsonSerializer.Serialize(entry));
        }
    }
}
