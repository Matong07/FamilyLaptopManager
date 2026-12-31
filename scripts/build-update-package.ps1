<#
.SYNOPSIS
Đóng gói bản cập nhật Client + Server (Self-Contained win-x64) thành một tệp ZIP duy nhất kèm mã băm SHA-256
để gửi cập nhật từ xa ngay trong ứng dụng Admin qua Radmin VPN (Settings -> Tự cập nhật Client).
#>
param(
    [string]$Version = "1.2.0",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$stageDir = Join-Path $root "publish-client-bundle"
$outDir = Join-Path $root "publish-updates"

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path "$stageDir\scripts", "$stageDir\Documentation" -Force | Out-Null

Write-Host "=== 1. Publish Self-Contained Server & Client ($Version / $Runtime) ===" -ForegroundColor Cyan
dotnet publish (Join-Path $root "Server\FamilyLaptopManager.Server.csproj") -c $Configuration -r $Runtime --self-contained true -o "$stageDir\Server"
if ($LASTEXITCODE -ne 0) { throw "Publish Server failed" }

dotnet publish (Join-Path $root "Client\FamilyLaptopManager.Client.csproj") -c $Configuration -r $Runtime --self-contained true -o "$stageDir\Client"
if ($LASTEXITCODE -ne 0) { throw "Publish Client failed" }

Copy-Item -Path (Join-Path $root "scripts\generate-vpn-cert.ps1") -Destination "$stageDir\scripts\" -Force
Copy-Item -Path (Join-Path $root "scripts\setup-client.ps1"),
                (Join-Path $root "scripts\update-client.ps1"),
                (Join-Path $root "scripts\start-client.ps1"),
                (Join-Path $root "scripts\uninstall-client.ps1"),
                (Join-Path $root "scripts\HUONG_DAN_CAI_DAT_CLIENT.txt") -Destination "$stageDir\" -Force
Copy-Item -Path (Join-Path $root "Documentation\*.md") -Destination "$stageDir\Documentation\" -Force

$zipPath = Join-Path $outDir "FamilyLaptopManager-Client-v$Version.zip"
if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }

Write-Host "=== 2. Tạo tệp nén gói cập nhật: $zipPath ===" -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = "$zipPath.sha256"
[IO.File]::WriteAllText($shaFile, "$hash  $(Split-Path -Leaf $zipPath)", (New-Object Text.UTF8Encoding($false)))

$sizeMb = [math]::Round(((Get-Item $zipPath).Length / 1MB), 1)
Write-Host "=== HOÀN TẤT GÓI CẬP NHẬT ===" -ForegroundColor Green
Write-Host "  Tệp ZIP : $zipPath ($sizeMb MB)"
Write-Host "  SHA-256 : $hash"
