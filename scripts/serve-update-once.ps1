<#
.SYNOPSIS
Mở máy chủ tải tệp TẠM THỜI DÙNG MỘT LẦN chỉ trên giao diện Radmin VPN để gửi gói cập nhật .zip sang máy Client.
Bảo mật:
- Chỉ lắng nghe trên IP Radmin VPN cục bộ (không mở 0.0.0.0 / Internet).
- Chỉ chấp nhận kết nối TCP từ đúng IP Radmin VPN của Client (-ClientRadminIp).
- Yêu cầu mã token dùng một lần ngẫu nhiên trong URL.
- Tạo quy tắc Firewall tối thiểu cho đúng 1 cổng + đúng IP Client trên adapter Radmin VPN và TỰ XÓA quy tắc ngay khi xong.
#>
param(
    [string]$ZipPath = "",
    [string]$AdminRadminIp = "26.10.0.10",
    [string]$ClientRadminIp = "26.10.0.20",
    [int]$Port = 5544,
    [string]$OneTimeToken = "",
    [int]$TimeoutMinutes = 10
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($ZipPath)) {
    $ZipPath = Join-Path (Split-Path -Parent $PSScriptRoot) "publish-updates\FamilyLaptopManager-Client-v1.3.1.zip"
}

if (-not (Test-Path $ZipPath)) {
    throw "Không tìm thấy tệp gói cập nhật: $ZipPath"
}

if ([string]::IsNullOrWhiteSpace($OneTimeToken)) {
    $bytes = New-Object byte[] 16
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $OneTimeToken = ([BitConverter]::ToString($bytes) -replace '-', '').ToLowerInvariant()
}

$expectedSha256 = (Get-FileHash -Path $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$fileInfo = Get-Item $ZipPath
$ruleName = "FLM Temporary Update Transfer (Radmin VPN Only)"
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

$listener = $null
try {
    if ($isAdmin) {
        Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        New-NetFirewallRule `
            -DisplayName $ruleName `
            -Direction Inbound `
            -Protocol TCP `
            -LocalPort $Port `
            -RemoteAddress $ClientRadminIp `
            -InterfaceAlias "Radmin VPN" `
            -Action Allow `
            -Profile Any | Out-Null
        Write-Host "[OK] Đã mở quy tắc Firewall tạm thời cổng $Port/TCP chỉ cho $ClientRadminIp trên Radmin VPN." -ForegroundColor Green
    } else {
        Write-Warning "Đang chạy không có quyền Administrator — Windows Firewall có thể chặn cổng $Port nếu chưa có quy tắc tạm."
    }

    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Parse($AdminRadminIp), $Port)
    $listener.Start()

    Write-Host ""
    Write-Host "=== ĐANG CHỜ MÁY CLIENT ($ClientRadminIp) TẢI GÓI CẬP NHẬT ===" -ForegroundColor Cyan
    Write-Host "  Lắng nghe : http://${AdminRadminIp}:${Port}/update.zip (tự tắt sau 1 lần tải hoặc $TimeoutMinutes phút)"
    Write-Host "  Tệp       : $($fileInfo.Name) ($([math]::Round($fileInfo.Length / 1MB, 1)) MB)"
    Write-Host "  SHA-256   : $expectedSha256"
    Write-Host ""

    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $delivered = $false

    while (-not $delivered -and (Get-Date) -lt $deadline) {
        if (-not $listener.Pending()) {
            Start-Sleep -Milliseconds 150
            continue
        }

        $client = $listener.AcceptTcpClient()
        try {
            $remoteIp = ([System.Net.IPEndPoint]$client.Client.RemoteEndPoint).Address.ToString()
            if ($remoteIp -ne $ClientRadminIp) {
                Write-Warning "Từ chối kết nối từ IP lạ: $remoteIp"
                continue
            }

            $stream = $client.GetStream()
            $stream.ReadTimeout = 10000
            $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::ASCII, $false, 1024, $true)
            $requestLine = $reader.ReadLine()
            while ($true) {
                $hdr = $reader.ReadLine()
                if ([string]::IsNullOrEmpty($hdr)) { break }
            }

            if ($null -eq $requestLine -or $requestLine -notmatch "^GET\s+/update\.zip\?token=([a-fA-F0-9]+)\s+HTTP/") {
                $resp403 = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.1 403 Forbidden`r`nContent-Length: 9`r`nConnection: close`r`n`r`nForbidden")
                $stream.Write($resp403, 0, $resp403.Length)
                Write-Warning "Từ chối yêu cầu sai đường dẫn/thiếu token từ $remoteIp"
                continue
            }

            $providedToken = $Matches[1].ToLowerInvariant()
            if ($providedToken -ne $OneTimeToken.ToLowerInvariant()) {
                $resp403 = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.1 403 Forbidden`r`nContent-Length: 13`r`nConnection: close`r`n`r`nInvalid token")
                $stream.Write($resp403, 0, $resp403.Length)
                Write-Warning "Từ chối token không khớp từ $remoteIp"
                continue
            }

            Write-Host "[$(Get-Date -Format HH:mm:ss)] Hợp lệ từ $remoteIp — đang gửi $($fileInfo.Name)..." -ForegroundColor Yellow
            $header = "HTTP/1.1 200 OK`r`nContent-Type: application/zip`r`nContent-Length: $($fileInfo.Length)`r`nConnection: close`r`n`r`n"
            $headerBytes = [System.Text.Encoding]::ASCII.GetBytes($header)
            $stream.Write($headerBytes, 0, $headerBytes.Length)

            $fs = [System.IO.File]::OpenRead($ZipPath)
            try {
                $fs.CopyTo($stream, 65536)
                $stream.Flush()
            } finally {
                $fs.Dispose()
            }

            Write-Host "[$(Get-Date -Format HH:mm:ss)] ĐÃ GỬI THÀNH CÔNG 100%! Đang đóng máy chủ tạm..." -ForegroundColor Green
            $delivered = $true
        } finally {
            $client.Close()
        }
    }

    if (-not $delivered) {
        Write-Warning "Hết thời gian chờ ($TimeoutMinutes phút) — đã tự động đóng máy chủ tạm."
    }
} finally {
    if ($null -ne $listener) {
        try { $listener.Stop() } catch {}
    }
    if ($isAdmin) {
        Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        Write-Host "[OK] Đã xóa sạch quy tắc Firewall tạm thời." -ForegroundColor Green
    }
}

Write-Host "Nhấn Enter để đóng cửa sổ..."
Read-Host | Out-Null
