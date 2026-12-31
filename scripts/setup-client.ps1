<#
.SYNOPSIS
Cài đặt Family Laptop Manager (Server + Client) trên laptop Windows 10.
- Sao chép vào C:\FamilyLaptopManager
- Sinh chứng thư TLS SAN hợp lệ cho IP Radmin VPN của Client (không tắt kiểm tra TLS)
- Lưu mật khẩu PFX bằng Windows DPAPI (không lưu mật khẩu văn bản thuần)
- Tạo quy tắc Windows Firewall tối thiểu: chỉ cổng 5443/TCP từ đúng IP Admin trên adapter Radmin VPN
- Xuất tệp CA công khai (flm-root-ca.cer) để copy ngược sang máy Admin
#>
param(
    [string]$AdminRadminIp = "26.10.0.10",
    [string]$ClientRadminIp = "26.10.0.20",
    [int]$Port = 5443,
    [string]$InstallDir = "C:\FamilyLaptopManager"
)

$ErrorActionPreference = "Stop"

# Yêu cầu quyền Administrator để tạo quy tắc Windows Firewall
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Vui lòng chạy PowerShell bằng quyền 'Run as Administrator' rồi thực thi lại setup-client.ps1."
    exit 1
}

$sourceRoot = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ClientRadminIp)) {
    $vpn = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceAlias -like "*Radmin*" -or $_.IPAddress -like "26.*" } |
        Select-Object -First 1
    if ($null -eq $vpn) {
        throw "Không tìm thấy IP Radmin VPN trên máy này. Hãy bật Radmin VPN trước."
    }
    $ClientRadminIp = $vpn.IPAddress
}

Write-Host "=== Cài đặt Family Laptop Manager trên Client ($ClientRadminIp) ===" -ForegroundColor Cyan
Write-Host "IP Admin được phép: $AdminRadminIp | Cổng: $Port | Thư mục cài: $InstallDir"

# 1. Dừng tiến trình cũ nếu đang chạy
Get-Process -Name "FamilyLaptopManager.Server", "FamilyLaptopManager.Client" -ErrorAction SilentlyContinue | Stop-Process -Force

# 2. Sao chép tệp vào thư mục cài đặt
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
foreach ($sub in @("Server", "Client", "scripts", "Documentation")) {
    $src = Join-Path $sourceRoot $sub
    if (Test-Path $src) {
        $dst = Join-Path $InstallDir $sub
        if (Test-Path $dst) { Remove-Item -Path $dst -Recurse -Force }
        Copy-Item -Path $src -Destination $dst -Recurse -Force
    }
}
foreach ($file in @("start-client.ps1", "uninstall-client.ps1", "HUONG_DAN_CAI_DAT_CLIENT.txt")) {
    $srcFile = Join-Path $sourceRoot $file
    if (Test-Path $srcFile) {
        Copy-Item -Path $srcFile -Destination (Join-Path $InstallDir $file) -Force
    }
}

# 3. Sinh mật khẩu chứng thư TLS ngẫu nhiên và bảo vệ bằng Windows DPAPI (CurrentUser)
$certsDir = Join-Path $InstallDir "certs"
New-Item -ItemType Directory -Path $certsDir -Force | Out-Null

$randBytes = New-Object byte[] 24
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($randBytes)
$rng.Dispose()
$plainPassword = [Convert]::ToBase64String($randBytes)

$securePass = ConvertTo-SecureString $plainPassword -AsPlainText -Force
$dpapiPath = Join-Path $certsDir "tls_pass.dpapi"
$securePass | ConvertFrom-SecureString | Set-Content -Path $dpapiPath -Encoding ASCII

# 4. Sinh chứng thư TLS SAN cho IP Client + 127.0.0.1 + localhost và tin cậy CA cục bộ
$env:FLM_TLS_CERT_PASSWORD = $plainPassword
$genScript = Join-Path $InstallDir "scripts\generate-vpn-cert.ps1"
& $genScript -RadminVpnIp $ClientRadminIp -OutputDir $certsDir -TrustCaLocally
Remove-Item Env:FLM_TLS_CERT_PASSWORD -ErrorAction SilentlyContinue

# 5. Cập nhật cấu hình Server & Client (KHÔNG lưu mật khẩu trong appsettings.json)
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$serverAppSettingsPath = Join-Path $InstallDir "Server\appsettings.json"
$serverJson = Get-Content -Path $serverAppSettingsPath -Raw | ConvertFrom-Json
$serverJson.Network.Port = $Port
$serverJson.Network.TargetHost = $ClientRadminIp
$serverJson.Network.AllowedPeerAddresses = @($AdminRadminIp)
$serverJson.Security.TlsCertificatePath = (Join-Path $certsDir "flm-server.pfx")
[System.IO.File]::WriteAllText($serverAppSettingsPath, ($serverJson | ConvertTo-Json -Depth 10), $utf8NoBom)

$clientAppSettingsPath = Join-Path $InstallDir "Client\appsettings.json"
$clientJson = Get-Content -Path $clientAppSettingsPath -Raw | ConvertFrom-Json
$clientJson.Network | Add-Member -NotePropertyName "Port" -NotePropertyValue $Port -Force
$clientJson.Network | Add-Member -NotePropertyName "PinnedCaCertificatePath" -NotePropertyValue (Join-Path $certsDir "flm-root-ca.cer") -Force
[System.IO.File]::WriteAllText($clientAppSettingsPath, ($clientJson | ConvertTo-Json -Depth 10), $utf8NoBom)

# 6. Quy tắc Windows Firewall tối thiểu (KHÔNG tắt Windows Firewall)
$ruleName = "Family Laptop Manager (Radmin VPN Only)"
Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
New-NetFirewallRule `
    -DisplayName $ruleName `
    -Direction Inbound `
    -Protocol TCP `
    -LocalPort $Port `
    -RemoteAddress $AdminRadminIp `
    -InterfaceAlias "Radmin VPN" `
    -Action Allow `
    -Profile Any | Out-Null

# 7. Xuất bản sao CA công khai (.cer, không chứa khóa bí mật) ngay tại thư mục nguồn (ổ ngoài) để mang sang máy Admin
$publicCaSrc = Join-Path $certsDir "flm-root-ca.cer"
$publicCaExport = Join-Path $sourceRoot "flm-root-ca-from-client.cer"
try {
    Copy-Item -Path $publicCaSrc -Destination $publicCaExport -Force
    Write-Host "Đã xuất tệp CA công khai để copy sang Admin: $publicCaExport" -ForegroundColor Green
} catch {
    Write-Host "Tệp CA công khai nằm tại: $publicCaSrc" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "=== CÀI ĐẶT THÀNH CÔNG ===" -ForegroundColor Green
Write-Host "Đang khởi chạy Server và Client..." -ForegroundColor Cyan
& (Join-Path $InstallDir "start-client.ps1")
