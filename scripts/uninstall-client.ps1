<#
.SYNOPSIS
Gỡ cài đặt sạch Family Laptop Manager trên laptop Client Windows 10:
- Dừng Server & Client
- Gỡ quy tắc Windows Firewall
- Xóa khóa tự khởi động (nếu đã bật)
- Xóa bí mật DPAPI, cache cục bộ và thư mục cài đặt
#>
param(
    [string]$InstallDir = "C:\FamilyLaptopManager"
)

$ErrorActionPreference = "Stop"

Write-Host "=== Gỡ cài đặt Family Laptop Manager (Client) ===" -ForegroundColor Yellow

Get-Process -Name "FamilyLaptopManager.Server", "FamilyLaptopManager.Client" -ErrorAction SilentlyContinue | Stop-Process -Force

$ruleName = "Family Laptop Manager (Radmin VPN Only)"
Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue

Remove-ItemProperty -Path "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "FamilyLaptopManager.Client" -ErrorAction SilentlyContinue

$localData = Join-Path $env:LOCALAPPDATA "FamilyLaptopManager"
if (Test-Path $localData) {
    Remove-Item -Path $localData -Recurse -Force
}

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
}

Write-Host "Đã gỡ sạch hoàn toàn Family Laptop Manager và mọi bí mật cục bộ." -ForegroundColor Green
