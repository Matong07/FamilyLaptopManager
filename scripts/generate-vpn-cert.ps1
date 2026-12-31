<#
.SYNOPSIS
Tạo cặp chứng thư TLS hợp lệ (Local CA + Server Certificate với SAN chứa IP Radmin VPN & 127.0.0.1)
để giao tiếp HTTPS giữa Admin (Windows 11) và Client/Server (Windows 10) mà KHÔNG phải tắt xác minh TLS.

.EXAMPLE
$env:FLM_TLS_CERT_PASSWORD = "Strong-Random-Password-Here"
powershell -ExecutionPolicy Bypass -File .\scripts\generate-vpn-cert.ps1 -RadminVpnIp 26.10.0.20 -TrustCaLocally
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$RadminVpnIp = "",

    [Parameter(Mandatory = $false)]
    [string]$OutputDir = "",

    [switch]$TrustCaLocally
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RadminVpnIp)) {
    $vpn = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceAlias -like "*Radmin*" -or $_.IPAddress -like "26.*" } |
        Select-Object -First 1
    if ($null -eq $vpn) {
        throw "Không phát hiện được IP Radmin VPN. Hãy truyền tham số -RadminVpnIp 26.x.x.x"
    }
    $RadminVpnIp = $vpn.IPAddress
}

$passwordPlain = $env:FLM_TLS_CERT_PASSWORD
if ([string]::IsNullOrWhiteSpace($passwordPlain)) {
    throw "Vui lòng đặt biến môi trường FLM_TLS_CERT_PASSWORD trước khi chạy script (không lưu mật khẩu trong script)."
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path (Split-Path -Parent $PSScriptRoot) "certs"
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$caCerPath = Join-Path $OutputDir "flm-root-ca.cer"
$serverPfxPath = Join-Path $OutputDir "flm-server.pfx"

Write-Host "Tạo chứng thư TLS cho IP Radmin VPN: $RadminVpnIp (+ 127.0.0.1, localhost)" -ForegroundColor Cyan

# Sử dụng .NET System.Security.Cryptography.X509Certificates.CertificateRequest
# để tạo Local CA và chứng thư Server chuẩn X.509 v3 có SAN IP + DNS.
Add-Type -AssemblyName System.Security

$caKey = [System.Security.Cryptography.RSA]::Create(2048)
$caReq = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest(
    "CN=Family Laptop Manager Local CA",
    $caKey,
    [System.Security.Cryptography.HashAlgorithmName]::SHA256,
    [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)

$caReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($true, $true, 0, $true)))
$caReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
        ([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign -bor
         [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::CrlSign), $true)))
$caReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension($caReq.PublicKey, $false)))

$now = [DateTimeOffset]::UtcNow
$caCert = $caReq.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears(5))

# Xuất file .cer công khai (KHÔNG chứa private key) để cài vào Trusted Root trên máy Admin & Client
[System.IO.File]::WriteAllBytes($caCerPath, $caCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

# Tạo Server TLS Certificate được ký bởi Local CA
$srvKey = [System.Security.Cryptography.RSA]::Create(2048)
$srvReq = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest(
    "CN=$RadminVpnIp",
    $srvKey,
    [System.Security.Cryptography.HashAlgorithmName]::SHA256,
    [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)

$srvReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($false, $false, 0, $true)))
$srvReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509KeyUsageExtension(
        ([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature -bor
         [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyEncipherment), $true)))

$ekuOids = New-Object System.Security.Cryptography.OidCollection
[void]$ekuOids.Add((New-Object System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"))) # Server Authentication
$srvReq.CertificateExtensions.Add(
    (New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($ekuOids, $false)))

$sanBuilder = New-Object System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
$sanBuilder.AddIpAddress([System.Net.IPAddress]::Parse($RadminVpnIp))
$sanBuilder.AddIpAddress([System.Net.IPAddress]::Loopback)
$sanBuilder.AddDnsName("localhost")
$srvReq.CertificateExtensions.Add($sanBuilder.Build())

$serial = New-Object byte[] 16
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($serial)
$rng.Dispose()
$srvCertPublic = $srvReq.Create($caCert, $now.AddMinutes(-5), $now.AddYears(2), $serial)
$srvCertWithKey = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($srvCertPublic, $srvKey)

$pfxBytes = $srvCertWithKey.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $passwordPlain)
[System.IO.File]::WriteAllBytes($serverPfxPath, $pfxBytes)

Write-Host "Đã tạo:" -ForegroundColor Green
Write-Host "  - CA công khai (cài vào Trusted Root trên Admin & Client): $caCerPath"
Write-Host "  - Server PFX (cấu hình Security:TlsCertificatePath):        $serverPfxPath"

if ($TrustCaLocally) {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store(
        [System.Security.Cryptography.X509Certificates.StoreName]::Root,
        [System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser)
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $store.Add($caCert)
    $store.Close()
    Write-Host "Đã thêm Local CA vào CurrentUser\Root trên máy này." -ForegroundColor Green
}

$caCert.Dispose()
$srvCertPublic.Dispose()
$srvCertWithKey.Dispose()
$caKey.Dispose()
$srvKey.Dispose()
