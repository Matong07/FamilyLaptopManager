using System.Windows;
using FamilyLaptopManager.Admin.Services;
using FamilyLaptopManager.Admin.ViewModels;
using FamilyLaptopManager.Admin.Views;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Logging;
using FamilyLaptopManager.Shared.Network;
using FamilyLaptopManager.Shared.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Admin;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true, reloadOnChange: true)
            .Build();

        var storageOptions = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.Configure<NetworkOptions>(configuration.GetSection(NetworkOptions.SectionName));
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddConfiguration(configuration.GetSection("Logging"));
            builder.AddProvider(new StructuredFileLoggerProvider(
                storageOptions.LogDirectory,
                filePrefix: "admin",
                maxFileSizeMb: storageOptions.MaxLogFileSizeMb,
                retainedFileCount: storageOptions.RetainedLogFileCount));
        });

        services.AddSingleton<IVpnInterfaceDetector, VpnInterfaceDetector>();
        services.AddSingleton<ISecretStore>(_ => new WindowsDpapiSecretStore());
        services.AddSingleton(_ => new ConnectionConfigStore("admin"));
        services.AddSingleton<INetworkService>(sp =>
            NetworkServiceFactory.Create(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<NetworkOptions>>(),
                sp.GetRequiredService<IVpnInterfaceDetector>(),
                sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<ThemeService>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_serviceProvider?.GetService<INetworkService>() is IAsyncDisposable asyncDisposable)
        {
            asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
