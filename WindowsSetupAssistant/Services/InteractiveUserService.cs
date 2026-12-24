// =============================================================
// Windows Setup Assistant v2 — Interactive User Context Service
// Author: Sebastian Santos
//
// Because WindowsSetupAssistant runs as Local System via ServiceUI,
// Environment.UserName is "SYSTEM" and HKCU maps to .DEFAULT.
// This service resolves the real signed-in interactive user (SID,
// username, profile path, session ID) and launches user-facing apps
// (Outlook, Teams, Explorer, wallpaper refresh) under the user's
// own token via WTSQueryUserToken + CreateProcessAsUser.
// =============================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WindowsSetupAssistant.Services
{
    public sealed class InteractiveUserInfo
    {
        public string Username { get; init; } = "";
        public string ProfilePath { get; init; } = "";
        public string? UserSid { get; init; }
        public int SessionId { get; init; }
        public bool IsRunningAsSystem { get; init; }
    }

    public static class InteractiveUserService
    {
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint NORMAL_PRIORITY_CLASS = 0x00000020;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll")]
        private static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUserW(
            IntPtr hToken,
            string? lpApplicationName,
            string lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string? lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static bool IsSystemProcess()
        {
            string u = Environment.UserName ?? "";
            return u.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) || u.EndsWith("$", StringComparison.Ordinal);
        }

        /// <summary>
        /// Resolves the actual signed-in interactive user's username, profile path,
        /// SID, and Windows session ID — even when running as SYSTEM via ServiceUI.
        /// </summary>
        public static InteractiveUserInfo ResolveInteractiveUser()
        {
            bool isSystem = IsSystemProcess();
            int sessionId = ResolveInteractiveSessionId();

            if (!isSystem)
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string? sid = FindSidForProfilePath(profile);
                return new InteractiveUserInfo
                {
                    Username = Environment.UserName,
                    ProfilePath = profile,
                    UserSid = sid,
                    SessionId = sessionId,
                    IsRunningAsSystem = false
                };
            }

            // 1. Prefer FORCEPOINT_OOBE_USER_PROFILE passed by launch-oobe.ps1
            string? envProfile = Environment.GetEnvironmentVariable("FORCEPOINT_OOBE_USER_PROFILE");
            if (!string.IsNullOrWhiteSpace(envProfile) && Directory.Exists(envProfile))
            {
                string? sid = FindSidForProfilePath(envProfile);
                string leafUser = Path.GetFileName(envProfile.TrimEnd('\\', '/'));
                return new InteractiveUserInfo
                {
                    Username = leafUser,
                    ProfilePath = envProfile,
                    UserSid = sid,
                    SessionId = sessionId,
                    IsRunningAsSystem = true
                };
            }

            // 2. Fallback: find loaded interactive user hive under HKU (S-1-5-21-*)
            try
            {
                using var profileList = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
                if (profileList != null)
                {
                    foreach (string sid in Registry.Users.GetSubKeyNames())
                    {
                        if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
                            sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                            continue;

                        using var pk = profileList.OpenSubKey(sid);
                        string? imgPath = pk?.GetValue("ProfileImagePath")?.ToString();
                        if (string.IsNullOrWhiteSpace(imgPath)) continue;

                        string expanded = Environment.ExpandEnvironmentVariables(imgPath);
                        if (!Directory.Exists(expanded)) continue;

                        string leaf = Path.GetFileName(expanded.TrimEnd('\\', '/'));
                        return new InteractiveUserInfo
                        {
                            Username = leaf,
                            ProfilePath = expanded,
                            UserSid = sid,
                            SessionId = sessionId,
                            IsRunningAsSystem = true
                        };
                    }
                }
            }
            catch { }

            return new InteractiveUserInfo
            {
                Username = Environment.UserName,
                ProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UserSid = null,
                SessionId = sessionId,
                IsRunningAsSystem = true
            };
        }

        public static RegistryKey? OpenInteractiveUserSubKey(string subKeyPath, bool writable = false)
        {
            var user = ResolveInteractiveUser();
            if (!user.IsRunningAsSystem)
            {
                return writable
                    ? Registry.CurrentUser.CreateSubKey(subKeyPath, true)
                    : Registry.CurrentUser.OpenSubKey(subKeyPath, false);
            }

            if (string.IsNullOrWhiteSpace(user.UserSid))
                return null;

            string fullPath = $"{user.UserSid}\\{subKeyPath.TrimStart('\\')}";
            return writable
                ? Registry.Users.CreateSubKey(fullPath, true)
                : Registry.Users.OpenSubKey(fullPath, false);
        }

        public static void DeleteInteractiveUserSubKeyTree(string subKeyPath)
        {
            var user = ResolveInteractiveUser();
            if (!user.IsRunningAsSystem)
            {
                Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
                return;
            }

            if (string.IsNullOrWhiteSpace(user.UserSid)) return;
            string fullPath = $"{user.UserSid}\\{subKeyPath.TrimStart('\\')}";
            Registry.Users.DeleteSubKeyTree(fullPath, throwOnMissingSubKey: false);
        }

        /// <summary>
        /// Launches a command under the signed-in interactive user's token when
        /// running as SYSTEM, or directly via Process.Start during interactive dev runs.
        /// </summary>
        public static bool LaunchAsInteractiveUser(string fileName, string arguments = "", bool hideWindow = false, Action<string>? log = null)
        {
            if (!IsSystemProcess())
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        UseShellExecute = !hideWindow,
                        CreateNoWindow = hideWindow,
                        WindowStyle = hideWindow ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
                    };
                    Process.Start(psi);
                    return true;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"       WARN Interactive launch failed for {fileName}: {ex.Message}");
                    return false;
                }
            }

            int sessionId = ResolveInteractiveSessionId();
            if (sessionId <= 0)
            {
                log?.Invoke("       WARN No active interactive session found for user launch.");
                return false;
            }

            IntPtr userToken = IntPtr.Zero;
            IntPtr envBlock = IntPtr.Zero;
            var pi = new PROCESS_INFORMATION();

            try
            {
                if (!WTSQueryUserToken((uint)sessionId, out userToken))
                {
                    int err = Marshal.GetLastWin32Error();
                    log?.Invoke($"       WARN WTSQueryUserToken(session {sessionId}) failed with Win32 error {err}");
                    return false;
                }

                CreateEnvironmentBlock(out envBlock, userToken, false);

                string quotedFile = fileName.Contains(' ') && !fileName.StartsWith('"')
                    ? $"\"{fileName}\""
                    : fileName;
                string cmdLine = string.IsNullOrWhiteSpace(arguments) ? quotedFile : $"{quotedFile} {arguments}";

                var si = new STARTUPINFO
                {
                    cb = Marshal.SizeOf<STARTUPINFO>(),
                    lpDesktop = @"winsta0\default"
                };

                uint flags = NORMAL_PRIORITY_CLASS | CREATE_UNICODE_ENVIRONMENT;
                if (hideWindow) flags |= CREATE_NO_WINDOW;

                bool ok = CreateProcessAsUserW(
                    userToken,
                    null,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    flags,
                    envBlock,
                    null,
                    ref si,
                    out pi);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    log?.Invoke($"       WARN CreateProcessAsUser failed (Win32 error {err}) for: {fileName}");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"       WARN User-context launch exception: {ex.Message}");
                return false;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                if (userToken != IntPtr.Zero) CloseHandle(userToken);
            }
        }

        private static int ResolveInteractiveSessionId()
        {
            try
            {
                var explorer = Process.GetProcessesByName("explorer")
                    .Where(p => p.SessionId > 0)
                    .OrderByDescending(p => p.StartTime)
                    .FirstOrDefault();
                if (explorer != null)
                    return explorer.SessionId;
            }
            catch { }

            try
            {
                uint consoleId = WTSGetActiveConsoleSessionId();
                if (consoleId != 0xFFFFFFFF && consoleId > 0)
                    return (int)consoleId;
            }
            catch { }

            return Process.GetCurrentProcess().SessionId;
        }

        private static string? FindSidForProfilePath(string profilePath)
        {
            if (string.IsNullOrWhiteSpace(profilePath)) return null;
            string normalizedTarget = profilePath.TrimEnd('\\', '/');

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
                if (key == null) return null;

                foreach (string sid in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(sid);
                    string? rawPath = sub?.GetValue("ProfileImagePath")?.ToString();
                    if (string.IsNullOrWhiteSpace(rawPath)) continue;

                    string expanded = Environment.ExpandEnvironmentVariables(rawPath).TrimEnd('\\', '/');
                    if (expanded.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                        return sid;
                }
            }
            catch { }

            return null;
        }
    }
}
