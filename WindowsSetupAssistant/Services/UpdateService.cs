// =============================================================
// Windows Setup Assistant v2 — Update & Security Service
// Author: Sebastian Santos
//
// v2 Fixes:
//   - Never prints raw BitLocker recovery passwords to disk logs
//   - Escrows recovery protector to Entra ID when available
//   - Properly invokes HP/Surface driver handlers when DriverUpdates=true
// =============================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public class UpdateService
    {
        public event Action<string>? LogMessage;
        public event Action<string>? StatusChanged;
        public event Action<int>? ProgressChanged;

        private readonly string _tempPath;
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };

        public UpdateService()
        {
            _tempPath = Path.Combine(Path.GetTempPath(), "WSAUpdates");
            Directory.CreateDirectory(_tempPath);
        }

        public async Task RunUpdatesAsync(UpdatePolicy policy, string architecture, CancellationToken ct)
        {
            Log("");
            LogTimestamp(new string('=', 64));
            LogTimestamp("  WINDOWS UPDATE & DRIVER CHECK");
            LogTimestamp($"  Architecture: {architecture.ToUpperInvariant()}");
            LogTimestamp(new string('=', 64));
            Log("");

            if (policy.WindowsUpdates)
            {
                StatusChanged?.Invoke("Scanning for Windows Updates...");
                LogTimestamp("  ┌─ Windows Update [SCAN]");
                int wuResult = await RunWindowsUpdateAsync(ct);
                if (wuResult == 0)
                    LogTimestamp("  └─ OK        Windows Update completed successfully");
                else if (wuResult == 3010 || wuResult == 1641)
                    LogTimestamp("  └─ OK        Windows Update completed (reboot required)");
                else
                    LogTimestamp($"  └─ WARN      Windows Update exited with code {wuResult}");
            }

            ProgressChanged?.Invoke(40);

            if (policy.DriverUpdates)
            {
                if (architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase))
                    await RunSurfaceDriversAsync(policy.Surface, ct);
                else
                    await RunHpDriversAsync(policy.Hp, ct);
            }

            ProgressChanged?.Invoke(75);

            StatusChanged?.Invoke("Verifying BitLocker disk encryption...");
            await EnableBitLockerAsync(ct);

            ProgressChanged?.Invoke(100);
            StatusChanged?.Invoke("Updates & security checks complete.");
        }

        private async Task EnableBitLockerAsync(CancellationToken ct)
        {
            LogTimestamp("  ┌─ BitLocker Encryption [CHECK]");

            // Note: Never log raw RecoveryPassword to stdout/disk logs.
            string script = @"
$drive = Get-BitLockerVolume -MountPoint 'C:' -ErrorAction SilentlyContinue
if ($null -eq $drive) {
    Write-Host '[BitLocker] BitLocker module not available on this edition of Windows'
    exit 0
}
if ($drive.ProtectionStatus -eq 'On') {
    Write-Host ""[BitLocker] Already enabled ($($drive.EncryptionPercentage)% encrypted)""
    exit 0
}
if ($drive.EncryptionPercentage -gt 0 -and $drive.ProtectionStatus -ne 'Off') {
    Write-Host ""[BitLocker] Encryption already in progress ($($drive.EncryptionPercentage)%)""
    exit 0
}
$mdmPolicy = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\FVE' -ErrorAction SilentlyContinue
if ($mdmPolicy) {
    Write-Host '[BitLocker] Managed by Intune/MDM policy — skipping manual enable'
    exit 0
}
$tpm = Get-Tpm -ErrorAction SilentlyContinue
if ($null -eq $tpm -or -not $tpm.TpmPresent -or -not $tpm.TpmReady) {
    Write-Host '[BitLocker] TPM not present or not ready — skipping'
    exit 0
}
try {
    Enable-BitLocker -MountPoint 'C:' -RecoveryPasswordProtector -SkipHardwareTest -ErrorAction Stop | Out-Null
    $recovery = (Get-BitLockerVolume -MountPoint 'C:').KeyProtector |
                Where-Object { $_.KeyProtectorType -eq 'RecoveryPassword' } |
                Select-Object -First 1
    if ($recovery) {
        Write-Host ""[BitLocker] Recovery Key Protector ID: $($recovery.KeyProtectorId) (key value intentionally not logged)""
        try {
            BackupToAAD-BitLockerKeyProtector -MountPoint 'C:' -KeyProtectorId $recovery.KeyProtectorId -ErrorAction Stop | Out-Null
            Write-Host '[BitLocker] Recovery key escrowed to Microsoft Entra ID'
        } catch {
            Write-Host '[BitLocker] Entra ID escrow skipped (MDM will escrow automatically)'
        }
    }
    Write-Host '[BitLocker] Encryption started in background'
    exit 0
} catch {
    Write-Host ""[BitLocker] Could not enable BitLocker: $($_.Exception.Message)""
    exit 1
}
";
            string scriptPath = Path.Combine(_tempPath, "EnableBitLocker.ps1");
            await File.WriteAllTextAsync(scriptPath, script, ct);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -NonInteractive -File \"{scriptPath}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            try
            {
                using var process = new Process { StartInfo = psi };
                process.Start();
                string stdout = await process.StandardOutput.ReadToEndAsync(ct);
                string stderr = await process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);

                foreach (var line in stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    Log($"       INFO {line.Trim()}");
                if (!string.IsNullOrWhiteSpace(stderr))
                    Log($"       WARN {stderr.Trim()[..Math.Min(200, stderr.Trim().Length)]}");

                LogTimestamp(process.ExitCode == 0
                    ? "  └─ OK        BitLocker check complete"
                    : $"  └─ WARN      BitLocker exited with code {process.ExitCode}");
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ WARN      BitLocker failed: {ex.Message}");
            }
            finally
            {
                try { File.Delete(scriptPath); } catch { }
            }
        }

        private async Task<int> RunWindowsUpdateAsync(CancellationToken ct)
        {
            string script = @"
$UpdateSession  = New-Object -ComObject Microsoft.Update.Session
$UpdateSearcher = $UpdateSession.CreateUpdateSearcher()
Write-Host '[WU] Searching for updates...'
$SearchResult = $UpdateSearcher.Search('IsInstalled=0 and Type=''Software'' and IsHidden=0')
$count = $SearchResult.Updates.Count
Write-Host ""[WU] Found $count pending update(s)""
if ($count -eq 0) { exit 0 }
$toDownload = New-Object -ComObject Microsoft.Update.UpdateColl
$toInstall  = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($u in $SearchResult.Updates) {
    if ($u.EulaAccepted -eq $false) { $u.AcceptEula() }
    $toDownload.Add($u) | Out-Null
}
$downloader = $UpdateSession.CreateUpdateDownloader()
$downloader.Updates = $toDownload
$downloader.Download() | Out-Null
foreach ($u in $SearchResult.Updates) {
    if ($u.IsDownloaded) { $toInstall.Add($u) | Out-Null; Write-Host ""[WU] Ready: $($u.Title)"" }
}
if ($toInstall.Count -eq 0) { exit 0 }
$installer = $UpdateSession.CreateUpdateInstaller()
$installer.Updates = $toInstall
$res = $installer.Install()
Write-Host ""[WU] Result code: $($res.ResultCode)""
if ($res.RebootRequired) { exit 3010 }
exit 0
";
            string scriptPath = Path.Combine(_tempPath, "WindowsUpdate.ps1");
            await File.WriteAllTextAsync(scriptPath, script, ct);

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -NonInteractive -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var process = new Process { StartInfo = psi };
                process.Start();
                string stdout = await process.StandardOutput.ReadToEndAsync(ct);
                string stderr = await process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);

                foreach (var line in stdout.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                    Log($"       OUT  {line.Trim()}");
                if (!string.IsNullOrWhiteSpace(stderr))
                    Log($"       ERR  {stderr.Trim()[..Math.Min(300, stderr.Trim().Length)]}");
                return process.ExitCode;
            }
            finally
            {
                try { File.Delete(scriptPath); } catch { }
            }
        }

        private async Task RunHpDriversAsync(HpDriverPolicy policy, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(policy.DownloadUrl)) return;
            StatusChanged?.Invoke("Downloading HP Image Assistant...");
            LogTimestamp("  ┌─ HP Image Assistant [DRIVER SCAN]");
            string hpiaExe = Path.Combine(_tempPath, "HPIA.exe");

            try
            {
                using var response = await _http.GetAsync(policy.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using (var fs = new FileStream(hpiaExe, FileMode.Create))
                    await response.Content.CopyToAsync(fs, ct);

                string args = policy.SilentArgs
                    .Replace("{tempDir}", _tempPath)
                    .Replace("{hpiaDir}", Path.GetDirectoryName(hpiaExe) ?? _tempPath);

                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = hpiaExe,
                        Arguments = args,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WorkingDirectory = _tempPath
                    }
                };
                proc.Start();
                await proc.WaitForExitAsync(ct);
                LogTimestamp(proc.ExitCode == 0
                    ? "  └─ OK        HP drivers updated"
                    : $"  └─ WARN      HPIA exited with code {proc.ExitCode}");
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ WARN      HP Image Assistant failed: {ex.Message}");
            }
            finally
            {
                try { File.Delete(hpiaExe); } catch { }
            }
        }

        private async Task RunSurfaceDriversAsync(SurfaceDriverPolicy policy, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(policy.DownloadUrl)) return;
            StatusChanged?.Invoke("Downloading Surface driver pack...");
            LogTimestamp("  ┌─ Surface Driver Pack [DRIVER INSTALL]");
            string fileName = Path.GetFileName(new Uri(policy.DownloadUrl).LocalPath);
            if (string.IsNullOrWhiteSpace(fileName) || !fileName.Contains('.')) fileName = "SurfaceDrivers.msi";
            string driverFile = Path.Combine(_tempPath, fileName);

            try
            {
                using var response = await _http.GetAsync(policy.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using (var fs = new FileStream(driverFile, FileMode.Create))
                    await response.Content.CopyToAsync(fs, ct);

                string exe = driverFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ? "msiexec" : driverFile;
                string args = driverFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                    ? $"/i \"{driverFile}\" {policy.SilentArgs}"
                    : policy.SilentArgs;

                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };
                proc.Start();
                await proc.WaitForExitAsync(ct);
                LogTimestamp(proc.ExitCode == 0 || proc.ExitCode == 3010
                    ? "  └─ OK        Surface drivers installed"
                    : $"  └─ WARN      Surface driver installer exited with code {proc.ExitCode}");
            }
            catch (Exception ex)
            {
                LogTimestamp($"  └─ WARN      Surface driver pack failed: {ex.Message}");
            }
            finally
            {
                try { File.Delete(driverFile); } catch { }
            }
        }

        private void LogTimestamp(string message) => LogMessage?.Invoke($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}");
        private void Log(string message) => LogMessage?.Invoke(message);
    }
}
