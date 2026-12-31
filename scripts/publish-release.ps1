param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publishRoot = Join-Path $root "publish"

Write-Host "=== Family Laptop Manager — Publish ($Configuration / $Runtime) ===" -ForegroundColor Cyan

if (Test-Path $publishRoot) {
    Remove-Item -Path $publishRoot -Recurse -Force
}

$selfContainedArg = if ($SelfContained) { "true" } else { "false" }

$projects = @(
    @{ Name = "Server"; Path = Join-Path $root "Server\FamilyLaptopManager.Server.csproj" },
    @{ Name = "Admin";  Path = Join-Path $root "Admin\FamilyLaptopManager.Admin.csproj" },
    @{ Name = "Client"; Path = Join-Path $root "Client\FamilyLaptopManager.Client.csproj" }
)

foreach ($p in $projects) {
    $outDir = Join-Path $publishRoot $p.Name
    Write-Host "Publishing $($p.Name) -> $outDir ..." -ForegroundColor Yellow
    dotnet publish $p.Path -c $Configuration -r $Runtime --self-contained $selfContainedArg -o $outDir
    if ($LASTEXITCODE -ne 0) {
        throw "Publish failed for $($p.Name)"
    }
}

Write-Host "Publish complete: $publishRoot" -ForegroundColor Green
