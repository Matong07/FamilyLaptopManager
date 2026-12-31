using System.Runtime.InteropServices;
using FamilyLaptopManager.Shared.Configuration;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Interfaces;
using Microsoft.Extensions.Options;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Thu thập thông số phần cứng THỰC TẾ của máy (CPU, RAM, ổ đĩa, pin, uptime, tên máy/OS)
/// bằng API chuẩn .NET và Win32 P/Invoke (không sinh dữ liệu giả lập).
/// </summary>
public sealed class SystemTelemetryService(
    IVpnInterfaceDetector vpnDetector,
    IOptions<NetworkOptions> networkOptions)
{
    private const double LowDiskWarningPercent = 15.0;
    private const double LowDiskWarningGb = 10.0;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    public async Task<DeviceDashboardSnapshotDto> CaptureSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var cpu = await MeasureCpuPercentAsync(cancellationToken);
        var (ramUsedMb, ramTotalMb) = ReadMemoryUsageMb();
        var (diskFreeGb, diskTotalGb, freePercent) = ReadSystemDriveUsage();
        var (batteryPercent, isCharging) = ReadBatteryStatus();
        var uptimeSeconds = Environment.TickCount64 / 1000L;
        var vpn = vpnDetector.DetectPreferredVpnInterface(networkOptions.Value.PreferredVpnInterfaceName);

        return new DeviceDashboardSnapshotDto(
            DeviceName: Environment.MachineName,
            WindowsUserName: Environment.UserName,
            OperatingSystem: RuntimeInformation.OSDescription,
            LocalVpnIp: vpn?.IpAddress,
            CpuUsagePercent: Math.Round(cpu, 1),
            RamUsedMb: Math.Round(ramUsedMb, 1),
            RamTotalMb: Math.Round(ramTotalMb, 1),
            DiskFreeGb: Math.Round(diskFreeGb, 2),
            DiskTotalGb: Math.Round(diskTotalGb, 2),
            IsDiskLowWarning: freePercent < LowDiskWarningPercent || diskFreeGb < LowDiskWarningGb,
            BatteryPercent: batteryPercent.HasValue ? Math.Round(batteryPercent.Value, 1) : null,
            IsCharging: isCharging,
            UptimeSeconds: uptimeSeconds,
            DeviceStatus: DeviceStatus.Online,
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    public static (double FreeGb, double TotalGb, double FreePercent) ReadSystemDriveUsage()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return (0, 0, 0);
            }

            var freeGb = drive.AvailableFreeSpace / (1024d * 1024d * 1024d);
            var totalGb = drive.TotalSize / (1024d * 1024d * 1024d);
            var freePercent = (drive.AvailableFreeSpace * 100d) / drive.TotalSize;
            return (freeGb, totalGb, freePercent);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private async Task<double> MeasureCpuPercentAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        if (!_hasCpuBaseline && GetSystemTimes(out var idle0, out var kernel0, out var user0))
        {
            _prevIdle = ToUInt64(idle0);
            _prevKernel = ToUInt64(kernel0);
            _prevUser = ToUInt64(user0);
            _hasCpuBaseline = true;
            await Task.Delay(180, cancellationToken);
        }

        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1))
        {
            return 0;
        }

        var idleNow = ToUInt64(idle1);
        var kernelNow = ToUInt64(kernel1);
        var userNow = ToUInt64(user1);

        var idleDiff = idleNow - _prevIdle;
        var totalDiff = (kernelNow - _prevKernel) + (userNow - _prevUser);

        _prevIdle = idleNow;
        _prevKernel = kernelNow;
        _prevUser = userNow;

        if (totalDiff == 0)
        {
            return 0;
        }

        var busy = totalDiff > idleDiff ? totalDiff - idleDiff : 0;
        return Math.Clamp((busy * 100d) / totalDiff, 0d, 100d);
    }

    private static (double UsedMb, double TotalMb) ReadMemoryUsageMb()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (0, 0);
        }

        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return (0, 0);
        }

        var totalMb = status.ullTotalPhys / (1024d * 1024d);
        var freeMb = status.ullAvailPhys / (1024d * 1024d);
        return (Math.Max(0, totalMb - freeMb), totalMb);
    }

    private static (double? Percent, bool? IsCharging) ReadBatteryStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, null);
        }

        if (!GetSystemPowerStatus(out var power))
        {
            return (null, null);
        }

        // 128 = No system battery; 255 = Unknown
        if ((power.BatteryFlag & 128) != 0 || power.BatteryLifePercent == 255)
        {
            return (null, null);
        }

        bool? charging = power.ACLineStatus switch
        {
            1 => true,
            0 => false,
            _ => null
        };

        return (power.BatteryLifePercent, charging);
    }

    private static ulong ToUInt64(FILETIME ft) =>
        ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
