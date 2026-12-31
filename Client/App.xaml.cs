using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using FamilyLaptopManager.Client.Services;
using FamilyLaptopManager.Client.ViewModels;
using FamilyLaptopManager.Client.Views;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Logging;
using FamilyLaptopManager.Shared.Network;
using FamilyLaptopManager.Shared.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Client;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\FamilyLaptopManager_Client_SingleInstance";
    private const string ShowWindowEventName = @"Local\FamilyLaptopManager_Client_ShowWindow";

    private ServiceProvider? _serviceProvider;
    private SystemTrayService? _trayService;
    private MainWindow? _mainWindow;
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private ManualResetEventSlim? _exitListenerSignal;
    private bool _isExplicitExit;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogStartupCrash("DispatcherUnhandledException", args.Exception);
            System.Windows.MessageBox.Show(
                $"Ứng dụng Client gặp lỗi không mong muốn:\n{args.Exception.Message}",
                "Family Laptop Manager — Client",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                // Nếu Client đang chạy (kể cả đang thu gọn dưới System Tray), bật cửa sổ đó lên tiền cảnh ngay.
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
                    existingEvent.Set();
                }
                catch
                {
                    // Bản chạy trước có thể là bản cũ chưa hỗ trợ tín hiệu EventWaitHandle — bỏ qua an toàn.
                }

                _isExplicitExit = true;
                Shutdown(0);
                return;
            }

            StartSingleInstanceActivationListener();
            EnsureLocalServerRunningInBackground();

            var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                .AddJsonFile($"appsettings.{environment}.json", optional: true, reloadOnChange: true)
                .Build();

            var storageOptions = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.Configure<NetworkOptions>(options =>
            {
                configuration.GetSection(NetworkOptions.SectionName).Bind(options);
                if (string.IsNullOrWhiteSpace(options.PinnedCaCertificatePath))
                {
                    var fallbackCa = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "certs", "flm-root-ca.cer"));
                    if (File.Exists(fallbackCa))
                    {
                        options.PinnedCaCertificatePath = fallbackCa;
                    }
                }
            });
            services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));

            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.AddConfiguration(configuration.GetSection("Logging"));
                builder.AddProvider(new StructuredFileLoggerProvider(
                    storageOptions.LogDirectory,
                    filePrefix: "client",
                    maxFileSizeMb: storageOptions.MaxLogFileSizeMb,
                    retainedFileCount: storageOptions.RetainedLogFileCount));
            });

            services.AddSingleton<IVpnInterfaceDetector, VpnInterfaceDetector>();
            services.AddSingleton<ISecretStore>(_ => new WindowsDpapiSecretStore());
            services.AddSingleton(_ => new ConnectionConfigStore("client"));
            services.AddSingleton<ClientPolicyCacheStore>();
            services.AddSingleton<StartupRegistrationService>();
            services.AddSingleton<ScreenTimeMonitorService>();
            services.AddSingleton<ConsentScreenShareService>();
            services.AddSingleton<ClientActivityMonitorService>();
            services.AddSingleton<ClientWebSafetyMonitorService>();
            services.AddSingleton<ClientThemeService>();
            services.AddSingleton<INetworkService>(sp =>
                NetworkServiceFactory.Create(
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<NetworkOptions>>(),
                    sp.GetRequiredService<IVpnInterfaceDetector>(),
                    sp.GetRequiredService<ILoggerFactory>()));
            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<MainWindow>();

            _serviceProvider = services.BuildServiceProvider();

            var themeService = _serviceProvider.GetRequiredService<ClientThemeService>();
            themeService.ApplySavedTheme();

            var viewModel = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            _mainWindow = _serviceProvider.GetRequiredService<MainWindow>();

            // Cho phép thu nhỏ về System Tray minh bạch; người dùng luôn mở lại bất kỳ lúc nào (nhấp đúp tray hoặc mở lại shortcut).
            _mainWindow.Closing += (_, args) =>
            {
                if (!_isExplicitExit)
                {
                    args.Cancel = true;
                    _mainWindow.Hide();
                    _trayService?.ShowBalloon(
                        "Family Laptop Manager — Client",
                        "Ứng dụng đang chạy trên thanh khay hệ thống. Nhấp đúp biểu tượng để mở lại hoặc chọn 'Thoát hoàn toàn'.");
                }
            };

            _trayService = new SystemTrayService(
                showWindow: () => Dispatcher.Invoke(ShowAndActivateMainWindow),
                refreshNetwork: () => Dispatcher.Invoke(() => viewModel.RefreshNetworkInfo()),
                exitApplication: () => Dispatcher.Invoke(async () =>
                {
                    var allowed = await viewModel.VerifyAdminPasswordInteractiveAsync("Thoát hoàn toàn Family Laptop Manager — Client");
                    if (!allowed)
                    {
                        return;
                    }

                    await viewModel.RecordClientExitAsync();
                    _isExplicitExit = true;
                    Shutdown();
                }));

            viewModel.SetTrayNotifier((title, message) =>
                Dispatcher.Invoke(() => _trayService?.ShowBalloon(title, message)));

            ShowAndActivateMainWindow();
        }
        catch (Exception ex)
        {
            LogStartupCrash("OnStartup", ex);
            System.Windows.MessageBox.Show(
                $"Không thể khởi chạy giao diện Family Laptop Manager — Client:\n{ex.Message}\n\nChi tiết lỗi đã ghi tại %LocalAppData%\\FamilyLaptopManager\\client-startup-error.log",
                "Lỗi khởi chạy — Family Laptop Manager Client",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _isExplicitExit = true;
            Shutdown(1);
        }
    }

    private static void EnsureLocalServerRunningInBackground()
    {
        try
        {
            if (Process.GetProcessesByName("FamilyLaptopManager.Server").Length > 0)
            {
                return;
            }

            var startScript = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "start-client.ps1"));
            var dpapiPass = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "certs", "tls_pass.dpapi"));
            if (!File.Exists(startScript) || !File.Exists(dpapiPass))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{startScript}\" -ServerOnly",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch
        {
            // Bỏ qua an toàn nếu đang chạy ở môi trường phát triển không có certs cục bộ.
        }
    }

    private void StartSingleInstanceActivationListener()
    {
        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        _exitListenerSignal = new ManualResetEventSlim(false);

        var listenerThread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _showWindowEvent, _exitListenerSignal.WaitHandle };
            while (true)
            {
                try
                {
                    var signaled = WaitHandle.WaitAny(handles);
                    if (signaled == 1)
                    {
                        break;
                    }

                    Dispatcher.BeginInvoke(ShowAndActivateMainWindow);
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "ClientSingleInstanceListener"
        };
        listenerThread.Start();
    }

    private void ShowAndActivateMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Activate();
        _mainWindow.Focus();
    }

    private static void LogStartupCrash(string stage, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FamilyLaptopManager");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "client-startup-error.log");
            File.AppendAllText(logPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] [{stage}] {ex}\r\n\r\n");
        }
        catch
        {
            // Bỏ qua nếu không thể ghi tệp lỗi.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _exitListenerSignal?.Set(); } catch { }
        _showWindowEvent?.Dispose();
        _exitListenerSignal?.Dispose();

        _trayService?.Dispose();
        if (_serviceProvider?.GetService<ClientActivityMonitorService>() is IAsyncDisposable actDisp)
        {
            actDisp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        if (_serviceProvider?.GetService<ClientWebSafetyMonitorService>() is IAsyncDisposable webDisp)
        {
            webDisp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        if (_serviceProvider?.GetService<ConsentScreenShareService>() is IAsyncDisposable shareDisp)
        {
            shareDisp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        if (_serviceProvider?.GetService<ScreenTimeMonitorService>() is IAsyncDisposable stDisp)
        {
            stDisp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        if (_serviceProvider?.GetService<INetworkService>() is IAsyncDisposable asyncDisposable)
        {
            asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        _serviceProvider?.Dispose();

        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
