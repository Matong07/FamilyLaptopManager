<#
.SYNOPSIS
Nâng cấp an toàn Family Laptop Manager (Server + Client) trên laptop Windows 10
MÀ KHÔNG LÀM MẤT chứng thư TLS, cơ sở dữ liệu SQLite, cấu hình hay token đã ghép nối với Admin.
- Dùng robocopy /MIR với /XD data logs và giữ appsettings.json nếu đã tồn tại (tự khôi phục nếu thiếu).
- Chờ tiến trình thoát hẳn và tự thử lại nếu Windows Defender còn giữ khóa tệp.
- Ghi log vào %LocalAppData%\FamilyLaptopManager\updates\last-update.log.
- Luôn khởi động lại Server & Client trong khối finally để không bao giờ kẹt trạng thái tắt.
#>
param(
    [string]$InstallDir = "C:\FamilyLaptopManager"
)

$ErrorActionPreference = "Stop"
$sourceRoot = $PSScriptRoot
$logDir = Join-Path $env:LOCALAPPDATA "FamilyLaptopManager\updates"
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
$logFile = Join-Path $logDir "last-update.log"

function Write-Log([string]$msg) {
    $line = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $msg"
    Add-Content -Path $logFile -Value $line -Encoding UTF8
    Write-Host $line
}

if (-not (Test-Path (Join-Path $InstallDir "certs\flm-server.pfx"))) {
    Write-Log "Chưa thấy bản cài đặt cũ tại $InstallDir — chuyển sang setup-client.ps1..."
    & (Join-Path $sourceRoot "setup-client.ps1") -InstallDir $InstallDir
    exit $LASTEXITCODE
}

Write-Log "=== Bắt đầu nâng cấp Family Laptop Manager từ $sourceRoot vào $InstallDir ==="

try {
    # 1. Dừng Server & Client và chờ tiến trình thoát hoàn toàn (tối đa 10 giây)
    Get-Process -Name "FamilyLaptopManager.Server", "FamilyLaptopManager.Client" -ErrorAction SilentlyContinue | Stop-Process -Force
    for ($i = 0; $i -lt 20; $i++) {
        $alive = Get-Process -Name "FamilyLaptopManager.Server", "FamilyLaptopManager.Client" -ErrorAction SilentlyContinue
        if (-not $alive) { break }
        Start-Sleep -Milliseconds 500
    }
    Start-Sleep -Seconds 2

    # 2. Đồng bộ tệp nhị phân bằng robocopy (tự thử lại nếu khóa file; KHÔNG xóa data, logs, appsettings.json!)
    $srvSrc = Join-Path $sourceRoot "Server"
    $srvDst = Join-Path $InstallDir "Server"
    if (Test-Path $srvSrc) {
        Write-Log "Đang đồng bộ Server..."
        $rcArgs = @($srvSrc, $srvDst, "/MIR", "/R:6", "/W:2", "/NFL", "/NDL", "/NJH", "/NP", "/XD", "data", "logs")
        if (Test-Path (Join-Path $srvDst "appsettings.json")) {
            $rcArgs += @("/XF", "appsettings.json")
        }
        & robocopy @rcArgs | Out-Null
        if ($LASTEXITCODE -gt 7) { throw "Robocopy Server thất bại với mã $LASTEXITCODE" }
    }

    $cliSrc = Join-Path $sourceRoot "Client"
    $cliDst = Join-Path $InstallDir "Client"
    if (Test-Path $cliSrc) {
        Write-Log "Đang đồng bộ Client..."
        $hadClientCfg = Test-Path (Join-Path $cliDst "appsettings.json")
        $rcArgs = @($cliSrc, $cliDst, "/MIR", "/R:6", "/W:2", "/NFL", "/NDL", "/NJH", "/NP", "/XD", "logs")
        if ($hadClientCfg) {
            $rcArgs += @("/XF", "appsettings.json")
        }
        & robocopy @rcArgs | Out-Null
        if ($LASTEXITCODE -gt 7) { throw "Robocopy Client thất bại với mã $LASTEXITCODE" }

        if (-not $hadClientCfg) {
            $cliCfgPath = Join-Path $cliDst "appsettings.json"
            $caCerPath = Join-Path $InstallDir "certs\flm-root-ca.cer"
            if ((Test-Path $cliCfgPath) -and (Test-Path $caCerPath)) {
                $cfg = Get-Content -Path $cliCfgPath -Raw | ConvertFrom-Json
                $cfg.Network | Add-Member -NotePropertyName PinnedCaCertificatePath -NotePropertyValue $caCerPath -Force
                $cfg | ConvertTo-Json -Depth 6 | Set-Content -Path $cliCfgPath -Encoding UTF8
            }
        }
    }

    $docSrc = Join-Path $sourceRoot "Documentation"
    $docDst = Join-Path $InstallDir "Documentation"
    if (Test-Path $docSrc) {
        & robocopy $docSrc $docDst /MIR /R:3 /W:1 /NFL /NDL /NJH /NP | Out-Null
    }

    foreach ($scriptFile in @("start-client.ps1", "update-client.ps1", "uninstall-client.ps1")) {
        $sf = Join-Path $sourceRoot $scriptFile
        if (Test-Path $sf) {
            Copy-Item -Path $sf -Destination (Join-Path $InstallDir $scriptFile) -Force
        }
    }

    Write-Log "=== Đồng bộ tệp nâng cấp thành công! ==="
} catch {
    Write-Log "LỖI NÂNG CẤP: $($_.Exception.Message)"
    throw
} finally {
    # Luôn khởi động lại Server & Client để không bao giờ kẹt trạng thái mất kết nối
    $startScript = Join-Path $InstallDir "start-client.ps1"
    if (Test-Path $startScript) {
        Write-Log "Đang khởi động lại Server & Client qua $startScript..."
        & $startScript -InstallDir $InstallDir -RestartServer
    }
}
