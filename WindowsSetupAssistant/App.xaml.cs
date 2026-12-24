// =============================================================
// Windows Setup Assistant
// Author: Sebastian Santos
// =============================================================
using System;
using System.IO;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace WindowsSetupAssistant
{
    public partial class App : Application
    {
        // Machine-wide single-instance guard. Global\ prefix lets this mutex
        // be seen across user sessions, so if another copy of the app is
        // already running (in this session or somehow another), we bail.
        private static Mutex? _singleInstanceMutex;
        private const string MutexName = @"Global\ForcepointOOBE-WindowsSetupAssistant";

        /// <summary>
        /// Per-user marker location. Derived from USERPROFILE so it always
        /// resolves to the logged-in user's profile, even after UAC elevation.
        /// </summary>
        public static string GetPerUserMarkerPath()
        {
            string userProfile = Environment.GetEnvironmentVariable("FORCEPOINT_OOBE_USER_PROFILE")
                ?? Environment.GetEnvironmentVariable("USERPROFILE")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localApp = Path.Combine(userProfile, @"AppData\Local\Forcepoint");
            return Path.Combine(localApp, "OOBEComplete.flag");
        }

        public static string GetMachineMarkerPath()
            => @"C:\ProgramData\Forcepoint\OOBE\OOBEComplete.flag";

        protected override void OnStartup(StartupEventArgs e)
        {
            string logFile = Path.Combine(
                @"C:\ProgramData\Forcepoint\OOBE\logs",
                $"app-startup-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            try { Directory.CreateDirectory(Path.GetDirectoryName(logFile)!); } catch { }

            void Log(string msg)
            {
                try { File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}"); }
                catch { }
            }

            // -----------------------------------------------------------
            // STEP 1: PER-USER MARKER CHECK — runs FIRST, before UAC.
            // If the marker exists, exit silently with zero user
            // interaction. No UAC prompt, no message box.
            // -----------------------------------------------------------
            string markerFile = GetPerUserMarkerPath();
            string machineMarker = GetMachineMarkerPath();
            Log($"Startup. User={Environment.UserName}, Marker path={markerFile}, Machine marker={machineMarker}");

            if (File.Exists(machineMarker) || File.Exists(markerFile))
            {
                Log("[SKIP] Completion marker found — OOBE already complete on this device. Exiting silently.");
                Shutdown();
                return;
            }

            // -----------------------------------------------------------
            // STEP 2: SINGLE-INSTANCE GUARD
            // Prevents a second copy from starting if the first one is
            // already running (e.g. duplicate Intune apps triggering the
            // Startup shortcut twice, or the app re-launching itself
            // during UAC elevation).
            // -----------------------------------------------------------
            bool createdNew;
            _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out createdNew);
            if (!createdNew)
            {
                Log("[SKIP] Another instance is already running. Exiting.");
                try { _singleInstanceMutex.Dispose(); } catch { }
                _singleInstanceMutex = null;
                Shutdown();
                return;
            }

            // -----------------------------------------------------------
            // STEP 3: ELEVATION CHECK
            // Only prompts for UAC if we're actually going to show the
            // UI. Repeat-logon users post-OOBE never see UAC because
            // Step 1 catches them first.
            // -----------------------------------------------------------
            if (!IsRunningAsAdministrator())
            {
                Log("Not elevated — requesting elevation via UAC.");
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Process.GetCurrentProcess().MainModule!.FileName,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(psi);
                }
                catch
                {
                    MessageBox.Show(
                        "This application requires administrator privileges to install software.\n\nPlease re-run as administrator.",
                        "Elevation Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                // Release mutex so the new elevated instance can grab it.
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex.Dispose(); } catch { }
                _singleInstanceMutex = null;
                Shutdown();
                return;
            }

            Log($"[START] Elevated, no marker — proceeding with setup on {Environment.MachineName}");
            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Release the mutex on clean shutdown
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            try { _singleInstanceMutex?.Dispose(); } catch { }
            _singleInstanceMutex = null;
            base.OnExit(e);
        }

        /// <summary>
        /// Writes the per-user OOBE completion marker. Idempotent - safe
        /// to call multiple times. Exposed as static so it can be called
        /// from multiple points in the flow (deployment complete,
        /// completion page loaded, close button).
        /// </summary>
        public static bool WriteMarker(string source)
        {
            try
            {
                string markerFile = GetPerUserMarkerPath();
                string? dir = Path.GetDirectoryName(markerFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                File.WriteAllText(markerFile,
                    $"Completed: {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                    $"Computer: {Environment.MachineName}{Environment.NewLine}" +
                    $"User: {Environment.UserName}{Environment.NewLine}" +
                    $"Source: {source}");

                // The normal Intune/ServiceUI flow runs as SYSTEM. Record
                // device completion so no future user on this computer sees
                // the assistant after it has succeeded once.
                string machineMarker = GetMachineMarkerPath();
                Directory.CreateDirectory(Path.GetDirectoryName(machineMarker)!);
                File.WriteAllText(machineMarker,
                    $"Completed: {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                    $"Computer: {Environment.MachineName}{Environment.NewLine}" +
                    $"Source: {source}");

                // Also log that we wrote it, so we have a trail even if the
                // file itself gets deleted later.
                string logFile = Path.Combine(@"C:\ProgramData\Forcepoint\OOBE\logs",
                    $"marker-write-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
                    File.AppendAllText(logFile,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  Marker written to {markerFile} (source: {source}){Environment.NewLine}");
                }
                catch { }
                return true;
            }
            catch (Exception ex)
            {
                // Best-effort log failure, but never block the caller.
                try
                {
                    string logFile = Path.Combine(@"C:\ProgramData\Forcepoint\OOBE\logs",
                        $"marker-write-FAILED-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                    Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
                    File.AppendAllText(logFile,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  Failed to write marker (source: {source}): {ex}{Environment.NewLine}");
                }
                catch { }
                return false;
            }
        }

        private static bool IsRunningAsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
