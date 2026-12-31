<#
.SYNOPSIS
Khởi chạy Family Laptop Manager Server và Client trên laptop Windows 10.
- Giải mã mật khẩu chứng thư TLS từ tệp DPAPI cục bộ và chỉ truyền qua biến môi trường của tiến trình con.
- Mặc định chạy Server ở chế độ nền (-WindowStyle Hidden) để KHÔNG hiện cửa sổ terminal đen dễ bấm nhầm tắt
  (ứng dụng Client vẫn luôn hiển thị minh bạch trên thanh System Tray và ghi log tại Server\logs\).
- Nếu muốn mở cửa sổ console Server để gỡ lỗi, truyền thêm tham số -ShowServerConsole.
#>
param(
    [string]$InstallDir = "",
    [switch]$RestartServer,
    [switch]$ServerOnly,
    [switch]$ShowServerConsole
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $PSScriptRoot
}

$dpapiPath = Join-Path $InstallDir "certs\tls_pass.dpapi"
if (-not (Test-Path $dpapiPath)) {
    throw "Chưa tìm thấy chứng thư TLS tại $dpapiPath. Hãy chạy setup-client.ps1 trước."
}

$serverExe = Join-Path $InstallDir "Server\FamilyLaptopManager.Server.exe"
$clientExe = Join-Path $InstallDir "Client\FamilyLaptopManager.Client.exe"
$caCerPath = Join-Path $InstallDir "certs\flm-root-ca.cer"
$clientAppSettings = Join-Path $InstallDir "Client\appsettings.json"

# Tự phục hồi Client\appsettings.json nếu chẳng may bị thiếu
if (-not (Test-Path $clientAppSettings)) {
    $defaultClientCfg = [ordered]@{
        Logging = @{ LogLevel = @{ Default = "Information" } }
        Network = [ordered]@{
            TransportMode = "RadminVpnDirect"
            TargetHost = ""
            Port = 5443
            RestrictBindToVpnInterface = $true
            PreferredVpnInterfaceName = "Radmin VPN"
            RequireHttps = $true
            ValidateServerCertificate = $true
            PinnedCaCertificatePath = $(if (Test-Path $caCerPath) { $caCerPath } else { $null })
            RequestTimeoutSeconds = 15
            HeartbeatIntervalSeconds = 15
            ReconnectDelaysSeconds = @(2, 5, 10, 20, 30)
        }
        Storage = @{ LogDirectory = "logs"; MaxLogFileSizeMb = 10; RetainedLogFileCount = 14 }
    }
    $defaultClientCfg | ConvertTo-Json -Depth 6 | Set-Content -Path $clientAppSettings -Encoding UTF8
}

$serverRunning = Get-Process -Name "FamilyLaptopManager.Server" -ErrorAction SilentlyContinue
if ($RestartServer -or (-not $serverRunning)) {
    $encrypted = Get-Content -Path $dpapiPath -Raw
    $securePass = ConvertTo-SecureString $encrypted.Trim()
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePass)
    try {
        $plainPass = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
    } finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }

    if ($serverRunning) {
        $serverRunning | Stop-Process -Force
        Start-Sleep -Seconds 1
    }

    $serverWindowStyle = if ($ShowServerConsole) { "Normal" } else { "Hidden" }
    $env:FLM_TLS_CERT_PASSWORD = $plainPass
    Start-Process -FilePath $serverExe -WorkingDirectory (Split-Path -Parent $serverExe) -WindowStyle $serverWindowStyle
    Remove-Item Env:FLM_TLS_CERT_PASSWORD -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

if (-not $ServerOnly) {
    # Luôn gọi Client.exe: bản v1.3.1+ sẽ tự đánh thức cửa sổ đang ẩn ở System Tray lên tiền cảnh.
    Start-Process -FilePath $clientExe -WorkingDirectory (Split-Path -Parent $clientExe)
}

Write-Host "Family Laptop Manager Server (chạy nền) & Client đã sẵn sàng!" -ForegroundColor Green
