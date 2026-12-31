using System.Net;
using System.Security.Claims;
using System.Text.Json.Serialization;
using FamilyLaptopManager.Server.Database;
using FamilyLaptopManager.Server.Hubs;
using FamilyLaptopManager.Server.Security;
using FamilyLaptopManager.Server.Services;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using FamilyLaptopManager.Shared.Logging;
using FamilyLaptopManager.Shared.Network;
using FamilyLaptopManager.Shared.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

// Bind cấu hình theo môi trường (appsettings.json + appsettings.{Environment}.json + env vars).
builder.Services.Configure<NetworkOptions>(builder.Configuration.GetSection(NetworkOptions.SectionName));
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.SectionName));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));

var networkOptions = builder.Configuration.GetSection(NetworkOptions.SectionName).Get<NetworkOptions>() ?? new NetworkOptions();
var securityOptions = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
var storageOptions = builder.Configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();

// Ghi log có cấu trúc dạng JSON Lines ra tệp + console.
builder.Logging.AddProvider(new StructuredFileLoggerProvider(
    storageOptions.LogDirectory,
    filePrefix: "server",
    maxFileSizeMb: storageOptions.MaxLogFileSizeMb,
    retainedFileCount: storageOptions.RetainedLogFileCount));

// Phát hiện giao diện Radmin VPN cục bộ và giới hạn Kestrel chỉ bind vào VPN IP (hoặc loopback khi dev).
var vpnDetector = new VpnInterfaceDetector();
var detectedVpn = vpnDetector.DetectPreferredVpnInterface(networkOptions.PreferredVpnInterfaceName);

builder.WebHost.ConfigureKestrel(serverOptions =>
{
    var listenAddresses = ResolveListenAddresses(networkOptions, detectedVpn, builder.Environment.IsDevelopment());
    foreach (var address in listenAddresses)
    {
        serverOptions.Listen(address, networkOptions.Port, listenOptions =>
        {
            if (networkOptions.RequireHttps)
            {
                var certPath = securityOptions.TlsCertificatePath;
                var certPassword = Environment.GetEnvironmentVariable(securityOptions.TlsCertificatePasswordEnvVar);

                if (!string.IsNullOrWhiteSpace(certPath) && File.Exists(certPath))
                {
                    listenOptions.UseHttps(certPath, certPassword);
                }
                else
                {
                    // Dùng chứng thư phát triển ASP.NET Core nếu chưa cấu hình PFX riêng.
                    listenOptions.UseHttps();
                }
            }
        });
    }
});

// SQLite EF Core
var dbPath = Path.IsPathRooted(storageOptions.DatabasePath)
    ? storageOptions.DatabasePath
    : Path.Combine(AppContext.BaseDirectory, storageOptions.DatabasePath);

builder.Services.AddDbContext<FamilyManagerDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

// Đăng ký dịch vụ nền tảng & bảo mật (Giai đoạn 2)
builder.Services.AddSingleton<IVpnInterfaceDetector>(vpnDetector);
builder.Services.AddSingleton<ISecretStore>(_ => new WindowsDpapiSecretStore());
builder.Services.AddSingleton<JwtSigningKeyProvider>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<SystemTelemetryService>();
builder.Services.AddSingleton<SecurityStatusService>();
builder.Services.AddSingleton<InstalledApplicationScanner>();
builder.Services.AddSingleton<UpdatePackageService>();
builder.Services.AddScoped<DatabaseInitializer>();
builder.Services.AddScoped<IAuditLogger, AuditLogger>();
builder.Services.AddScoped<PairingService>();

// Xác thực JWT + kiểm tra thu hồi quyền theo thời gian thực trên SQLite
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtSigningKeyProvider, IOptions<SecurityOptions>>((jwtOptions, keyProvider, secOpts) =>
    {
        var security = secOpts.Value;
        jwtOptions.RequireHttpsMetadata = networkOptions.RequireHttps;
        jwtOptions.SaveToken = false;
        jwtOptions.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = security.TokenIssuer,
            ValidateAudience = true,
            ValidAudience = security.TokenAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = keyProvider.GetSigningKey(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = ClaimTypes.Role
        };

        jwtOptions.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // Hỗ trợ SignalR WebSocket gửi token qua query string chỉ cho /hubs/family.
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/hubs/family"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var deviceIdText = context.Principal?.FindFirst(AuthConstants.ClaimDeviceId)?.Value;
                var tokenVersionText = context.Principal?.FindFirst(AuthConstants.ClaimTokenVersion)?.Value;

                if (!Guid.TryParse(deviceIdText, out var deviceId) ||
                    !int.TryParse(tokenVersionText, out var tokenVersion))
                {
                    context.Fail("Thiếu thông tin định danh thiết bị trong token.");
                    return;
                }

                var pairingService = context.HttpContext.RequestServices.GetRequiredService<PairingService>();
                var isActive = await pairingService.IsTokenActiveAsync(deviceId, tokenVersion, context.HttpContext.RequestAborted);
                if (!isActive)
                {
                    var auditLogger = context.HttpContext.RequestServices.GetRequiredService<IAuditLogger>();
                    await auditLogger.LogAsync(
                        AuditEventType.AuthorizationDenied,
                        AuditStatus.Denied,
                        context.Principal?.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Unknown",
                        "Từ chối token đã bị thu hồi hoặc đã xoay vòng phiên bản.",
                        deviceId: deviceId,
                        sourceIp: context.HttpContext.Connection.RemoteIpAddress?.ToString(),
                        cancellationToken: context.HttpContext.RequestAborted);

                    context.Fail("Token đã bị thu hồi hoặc không còn hiệu lực.");
                }
            },
            OnChallenge = async context =>
            {
                var auditLogger = context.HttpContext.RequestServices.GetService<IAuditLogger>();
                if (auditLogger is not null)
                {
                    await auditLogger.LogAsync(
                        AuditEventType.AuthorizationDenied,
                        AuditStatus.Denied,
                        "Unauthenticated",
                        $"Từ chối yêu cầu chưa xác thực tại {context.HttpContext.Request.Method} {context.HttpContext.Request.Path}.",
                        sourceIp: context.HttpContext.Connection.RemoteIpAddress?.ToString(),
                        cancellationToken: context.HttpContext.RequestAborted);
                }

                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail("Yêu cầu xác thực thiết bị hợp lệ.", "UNAUTHORIZED"),
                    context.HttpContext.RequestAborted);
            },
            OnForbidden = async context =>
            {
                var auditLogger = context.HttpContext.RequestServices.GetRequiredService<IAuditLogger>();
                await auditLogger.LogAsync(
                    AuditEventType.AuthorizationDenied,
                    AuditStatus.Denied,
                    context.HttpContext.User.FindFirst(AuthConstants.ClaimDeviceName)?.Value ?? "Unknown",
                    $"Từ chối truy cập thiếu quyền tại {context.HttpContext.Request.Method} {context.HttpContext.Request.Path}.",
                    sourceIp: context.HttpContext.Connection.RemoteIpAddress?.ToString(),
                    cancellationToken: context.HttpContext.RequestAborted);

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail("Thiết bị không đủ quyền thực hiện thao tác này.", "FORBIDDEN"),
                    context.HttpContext.RequestAborted);
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthConstants.PolicyAdminOnly, policy =>
        policy.RequireAuthenticatedUser().RequireRole(nameof(DeviceRole.Admin)));

    options.AddPolicy(AuthConstants.PolicyAuthenticatedDevice, policy =>
        policy.RequireAuthenticatedUser().RequireRole(nameof(DeviceRole.Admin), nameof(DeviceRole.Client)));
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });
builder.Services.AddSignalR(options =>
    {
        options.MaximumReceiveMessageSize = 2 * 1024 * 1024; // 2 MB cho khung hình chia sẻ màn hình có chấp thuận
    })
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Family Laptop Manager API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Nhập JWT access token đã cấp sau khi ghép nối thiết bị."
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Khởi tạo SQLite và ghi nhật ký khởi động.
using (var scope = app.Services.CreateScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
    await initializer.InitializeAsync();

    var auditLogger = scope.ServiceProvider.GetRequiredService<IAuditLogger>();
    await auditLogger.LogAsync(
        AuditEventType.SystemStartup,
        AuditStatus.Success,
        "Server",
        $"Server khởi động ở chế độ {networkOptions.TransportMode} trên cổng {networkOptions.Port}.",
        details: detectedVpn is null
            ? "Chưa phát hiện giao diện Radmin VPN đang hoạt động."
            : $"Radmin VPN: {detectedVpn.InterfaceName} ({detectedVpn.IpAddress})");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (networkOptions.RequireHttps)
{
    app.UseHttpsRedirection();
}

app.UseMiddleware<PeerAddressGuardMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<FamilyManagerHub>("/hubs/family");

app.Lifetime.ApplicationStopping.Register(() =>
{
    using var scope = app.Services.CreateScope();
    var auditLogger = scope.ServiceProvider.GetRequiredService<IAuditLogger>();
    auditLogger.LogAsync(
        AuditEventType.SystemShutdown,
        AuditStatus.Success,
        "Server",
        "Server đang dừng hoạt động.")
        .GetAwaiter().GetResult();
});

app.Run();

static IReadOnlyList<IPAddress> ResolveListenAddresses(
    NetworkOptions options,
    FamilyLaptopManager.Shared.DTOs.VpnInterfaceInfoDto? detectedVpn,
    bool isDevelopment)
{
    var addresses = new List<IPAddress>();

    if (!string.IsNullOrWhiteSpace(options.TargetHost) &&
        IPAddress.TryParse(options.TargetHost.Trim(), out var configuredIp))
    {
        addresses.Add(configuredIp);
    }
    else if (detectedVpn is not null && IPAddress.TryParse(detectedVpn.IpAddress, out var vpnIp))
    {
        addresses.Add(vpnIp);
    }

    // Luôn cho phép 127.0.0.1 cục bộ để ứng dụng Client WPF trên cùng máy giao tiếp an toàn
    // (127.0.0.1 không thể truy cập từ mạng ngoài / Internet).
    if (!addresses.Contains(IPAddress.Loopback))
    {
        addresses.Add(IPAddress.Loopback);
    }

    if (addresses.Count == 0)
    {
        if (options.RestrictBindToVpnInterface)
        {
            // Tuyệt đối không bind ra 0.0.0.0/Internet khi RestrictBindToVpnInterface = true.
            addresses.Add(IPAddress.Loopback);
        }
        else
        {
            addresses.Add(IPAddress.Any);
        }
    }

    return addresses;
}

public partial class Program;
