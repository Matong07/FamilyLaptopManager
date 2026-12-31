using System.Diagnostics;
using System.Text;
using FamilyLaptopManager.Shared.DTOs;

namespace FamilyLaptopManager.Server.Services;

/// <summary>
/// Truy vấn chỉ-đọc (read-only) trạng thái Windows Firewall, Microsoft Defender và Windows Update
/// bằng PowerShell -EncodedCommand (UTF-16LE Base64) để tránh lỗi escape dấu nháy.
/// </summary>
public sealed class SecurityStatusService
{
    public async Task<SecurityStatusDto> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        var (freeGb, _, freePercent) = SystemTelemetryService.ReadSystemDriveUsage();
        var isDiskLow = freePercent < 15.0 || freeGb < 10.0;

        if (!OperatingSystem.IsWindows())
        {
            return new SecurityStatusDto(
                "Không hỗ trợ ngoài Windows",
                "Không hỗ trợ ngoài Windows",
                "Không hỗ trợ ngoài Windows",
                isDiskLow,
                Math.Round(freePercent, 1),
                Math.Round(freeGb, 2),
                null,
                DateTimeOffset.UtcNow);
        }

        const string firewallScript = """
            $profiles = Get-NetFirewallProfile -ErrorAction Stop
            ($profiles | ForEach-Object { "$($_.Name)=$($_.Enabled)" }) -join ', '
            """;

        const string defenderScript = """
            try {
                $s = Get-MpComputerStatus -ErrorAction Stop
                "RealTime=$($s.RealTimeProtectionEnabled), Antivirus=$($s.AntivirusEnabled), DefAgeDays=$($s.AntivirusSignatureAge)"
            } catch {
                $svc = Get-Service WinDefend -ErrorAction SilentlyContinue
                if ($svc) { "WinDefendService=$($svc.Status)" } else { "Không xác định" }
            }
            """;

        const string updateScript = """
            $svc = Get-Service wuauserv -ErrorAction Stop
            $hotfix = Get-HotFix -ErrorAction SilentlyContinue | Sort-Object InstalledOn -Descending | Select-Object -First 1
            if ($hotfix -and $hotfix.InstalledOn) {
                "Service=$($svc.Status), Bản vá gần nhất=$($hotfix.HotFixID) ($($hotfix.InstalledOn.ToString('dd/MM/yyyy')))"
            } else {
                "Service=$($svc.Status)"
            }
            """;

        var firewallTask = RunEncodedPowerShellAsync(firewallScript, cancellationToken);
        var defenderTask = RunEncodedPowerShellAsync(defenderScript, cancellationToken);
        var updateTask = RunEncodedPowerShellAsync(updateScript, cancellationToken);

        await Task.WhenAll(firewallTask, defenderTask, updateTask);

        var note = isDiskLow
            ? $"Cảnh báo: Ổ hệ thống sắp đầy ({freeGb:F1} GB trống, {freePercent:F1}%)."
            : "Dung lượng ổ hệ thống ở mức an toàn.";

        return new SecurityStatusDto(
            WindowsFirewallStatus: await firewallTask,
            MicrosoftDefenderStatus: await defenderTask,
            WindowsUpdateStatus: await updateTask,
            IsDiskLowWarning: isDiskLow,
            SystemDriveFreePercent: Math.Round(freePercent, 1),
            SystemDriveFreeGb: Math.Round(freeGb, 2),
            Notes: note,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private static async Task<string> RunEncodedPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!process.Start())
            {
                return "Không thể khởi tạo truy vấn";
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            var output = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);

            var trimmed = output.Trim();
            return string.IsNullOrWhiteSpace(trimmed) ? "Không truy vấn được (cần quyền)" : trimmed;
        }
        catch (OperationCanceledException)
        {
            return "Hết thời gian truy vấn";
        }
        catch
        {
            return "Không truy vấn được (bị giới hạn bởi hệ điều hành)";
        }
    }
}
