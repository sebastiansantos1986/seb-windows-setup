// =============================================================
// Forcepoint OOBE Bootstrapper v2
//
// Improvements over v1:
//   - Registers locked *.new files with MoveFileEx(MOVEFILE_DELAY_UNTIL_REBOOT)
//     so in-use payload upgrades apply cleanly on next reboot.
// =============================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

[assembly: SupportedOSPlatform("windows")]

class Program
{
    const string InstallRoot   = @"C:\ProgramData\Forcepoint\OOBE";
    const string LogPath       = @"C:\ProgramData\Forcepoint\OOBE-install.log";
    const string ShortcutName  = "ForcepointOOBE.lnk";
    const string TaskName      = "ForcepointOOBE";
    const string InstallMarker = ".installed-v7";

    // TESTING FLAG: true = app runs in dry-run mode (simulated installs)
    // Set false for Intune / production packaging.
    const bool DryRunForTesting = false;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    const uint MB_OK = 0x00000000;
    const uint MB_ICONERROR = 0x00000010;
    const uint MOVEFILE_REPLACE_EXISTING = 0x00000001;
    const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;

    [STAThread]
    static int Main()
    {
        try
        {
            Log("=== Bootstrapper v2 starting ===");
            Log($"Running as: {Environment.UserName}");
            Log($"DryRunForTesting = {DryRunForTesting}");

            string arch = DetectArch();
            string sourceDir = Path.Combine(AppContext.BaseDirectory, arch);
            if (!Directory.Exists(sourceDir))
                throw new DirectoryNotFoundException($"Payload missing: {sourceDir}");

            CopyPayload(sourceDir, InstallRoot);
            MigrateCompletionState();

            string exe = Path.Combine(InstallRoot, "WindowsSetupAssistant.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("Missing: " + exe);

            CleanupOldMechanisms();
            CreateSystemLogonTask();

            string installedAt = DateTime.UtcNow.ToString("o");
            File.WriteAllText(Path.Combine(InstallRoot, InstallMarker), installedAt);
            File.WriteAllText(Path.Combine(InstallRoot, ".installed"), installedAt);

            int runResult = RunSilent("schtasks.exe", $"/Run /TN \"{TaskName}\"");
            Log(runResult == 0
                ? "SYSTEM launcher task started for the current session."
                : $"Launcher task could not start immediately (exit {runResult}); it will run at next logon.");
            Log("Bootstrapper complete.");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"FATAL: {ex}");
            Error($"Setup failed:\n\n{ex.Message}");
            return 1;
        }
    }

    static string DetectArch()
        => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    static void MigrateCompletionState()
    {
        string machineMarker = Path.Combine(InstallRoot, "OOBEComplete.flag");
        if (File.Exists(machineMarker))
        {
            Log("Machine completion marker already exists.");
            return;
        }

        try
        {
            foreach (string profile in Directory.GetDirectories(@"C:\Users"))
            {
                string userMarker = Path.Combine(profile, @"AppData\Local\Forcepoint\OOBEComplete.flag");
                if (!File.Exists(userMarker)) continue;

                File.WriteAllText(machineMarker,
                    $"Migrated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                    $"Existing marker: {userMarker}{Environment.NewLine}");
                Log($"Migrated existing completion state from: {userMarker}");
                return;
            }
        }
        catch (Exception ex)
        {
            Log($"Completion-state migration warning: {ex.Message}");
        }
    }

    static void CopyPayload(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string src in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, src);
            string dst = Path.Combine(destDir, rel);
            string? parent = Path.GetDirectoryName(dst);
            if (parent != null) Directory.CreateDirectory(parent);
            try
            {
                File.Copy(src, dst, overwrite: true);
            }
            catch (IOException) when (File.Exists(dst))
            {
                string staged = dst + ".new";
                File.Copy(src, staged, overwrite: true);
                bool queued = MoveFileEx(staged, dst, MOVEFILE_DELAY_UNTIL_REBOOT | MOVEFILE_REPLACE_EXISTING);
                Log($"  Staged (in use): {staged} (queued for reboot swap: {queued})");
            }
        }
        Log($"Payload copied to {destDir}");
    }

    static void CleanupOldMechanisms()
    {
        try { RunSilent("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F"); } catch { }
        try
        {
            string oldShortcut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                ShortcutName);
            if (File.Exists(oldShortcut))
            {
                File.Delete(oldShortcut);
                Log($"Removed old Startup shortcut: {oldShortcut}");
            }
        }
        catch (Exception ex) { Log($"Could not remove old Startup shortcut: {ex.Message}"); }
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Active Setup\Installed Components", writable: true);
            k?.DeleteSubKey("{B3F9A2D4-7E1C-4A88-9F3C-2D5E8B1A7C42}", throwOnMissingSubKey: false);
        }
        catch { }
        Log("Cleaned up old task, Startup shortcut, and Active Setup artefacts (if any).");
    }

    static void CreateSystemLogonTask()
    {
        string launcher = Path.Combine(InstallRoot, "launch-oobe.ps1");
        string serviceUi = Path.Combine(InstallRoot, "ServiceUI.exe");
        if (!File.Exists(launcher)) throw new FileNotFoundException("Missing launcher: " + launcher);
        if (!File.Exists(serviceUi)) throw new FileNotFoundException("Missing ServiceUI: " + serviceUi);

        string exeArgs = DryRunForTesting ? " -ExeArgs --dry-run" : "";
        string taskCommand = $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {launcher}{exeArgs}";
        int result = RunSilent("schtasks.exe",
            $"/Create /TN \"{TaskName}\" /SC ONLOGON /RU SYSTEM /RL HIGHEST /TR \"{taskCommand}\" /F");
        if (result != 0)
            throw new Exception($"Task Scheduler returned exit code {result}. See {LogPath} for schtasks output.");

        Log($"SYSTEM logon task created: {TaskName}");
    }

    static int RunSilent(string file, string args)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        var output = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) output.AppendLine("OUT " + e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) output.AppendLine("ERR " + e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        if (output.Length > 0) Log($"{file} {args}{Environment.NewLine}{output.ToString().TrimEnd()}");
        return p.ExitCode;
    }

    static void Log(string msg)
    {
        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}";
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, line);
        }
        catch { }
    }

    static void Error(string msg)
    {
        if (Environment.UserName.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) || !Environment.UserInteractive)
        {
            Log("Error UI suppressed in non-interactive SYSTEM context: " + msg);
            return;
        }
        MessageBox(IntPtr.Zero, msg, "Forcepoint Setup - Error", MB_OK | MB_ICONERROR);
    }
}
